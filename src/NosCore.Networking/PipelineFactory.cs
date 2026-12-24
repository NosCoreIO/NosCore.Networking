//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NosCore.Networking.Encoding;
using NosCore.Networking.Encoding.Filter;
using NosCore.Networking.Filters;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionRef;
using NosCore.Shared.Enumerations;
using NosCore.Shared.I18N;
using SuperSocket.ProtoBase;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking
{
    /// <summary>
    /// Factory class responsible for creating and configuring network channel pipelines.
    /// </summary>
    public class PipelineFactory : IPipelineFilterFactory<NosPackageInfo>
    {
        private readonly IDecoder _decoder;
        private readonly ISessionRefHolder _sessionRefHolder;
        private readonly IEnumerable<IRequestFilter> _requestFilters;
        private readonly IPipelineConfiguration _pipelineConfiguration;
        private readonly Func<INetworkClient> _clientFactory;
        private readonly Func<NosPackageInfo, INetworkClient, Task> _packetHandler;
        private readonly Action<INetworkClient>? _disconnectHandler;
        private readonly ILogger<PipelineFactory>? _logger;
        private readonly ILogLanguageLocalizer<LogLanguageKey>? _logLanguage;

        private readonly ConcurrentDictionary<string, (INetworkClient Client, NetworkChannel Channel)> _clientsBySession = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="PipelineFactory"/> class.
        /// </summary>
        /// <param name="decoder">The decoder for incoming packets.</param>
        /// <param name="sessionRefHolder">The session reference holder.</param>
        /// <param name="requestFilters">The collection of request filters to apply.</param>
        /// <param name="pipelineConfiguration">The pipeline configuration settings.</param>
        /// <param name="clientFactory">Factory function to create network client instances.</param>
        /// <param name="packetHandler">Handler for processing received packets.</param>
        /// <param name="disconnectHandler">Handler for processing client disconnections.</param>
        /// <param name="logger">The logger instance.</param>
        /// <param name="logLanguage">The localized log language provider.</param>
        public PipelineFactory(IDecoder decoder, ISessionRefHolder sessionRefHolder,
            IEnumerable<IRequestFilter> requestFilters, IPipelineConfiguration pipelineConfiguration,
            Func<INetworkClient> clientFactory, Action<NosPackageInfo, INetworkClient> packetHandler,
            Action<INetworkClient>? disconnectHandler = null,
            ILogger<PipelineFactory>? logger = null, ILogLanguageLocalizer<LogLanguageKey>? logLanguage = null)
            : this(decoder, sessionRefHolder, requestFilters, pipelineConfiguration, clientFactory,
                (package, client) =>
                {
                    packetHandler(package, client);
                    return Task.CompletedTask;
                }, disconnectHandler, logger, logLanguage)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PipelineFactory"/> class with a packet handler
        /// that is awaited, so a session's next frame is read only once the current one is handled.
        /// </summary>
        /// <param name="decoder">The decoder for incoming packets.</param>
        /// <param name="sessionRefHolder">The session reference holder.</param>
        /// <param name="requestFilters">The collection of request filters to apply.</param>
        /// <param name="pipelineConfiguration">The pipeline configuration settings.</param>
        /// <param name="clientFactory">Factory function to create network client instances.</param>
        /// <param name="packetHandler">Handler for processing received packets, awaited per frame.</param>
        /// <param name="disconnectHandler">Handler for processing client disconnections.</param>
        /// <param name="logger">The logger instance.</param>
        /// <param name="logLanguage">The localized log language provider.</param>
        public PipelineFactory(IDecoder decoder, ISessionRefHolder sessionRefHolder,
            IEnumerable<IRequestFilter> requestFilters, IPipelineConfiguration pipelineConfiguration,
            Func<INetworkClient> clientFactory, Func<NosPackageInfo, INetworkClient, Task> packetHandler,
            Action<INetworkClient>? disconnectHandler = null,
            ILogger<PipelineFactory>? logger = null, ILogLanguageLocalizer<LogLanguageKey>? logLanguage = null)
        {
            _decoder = decoder;
            _sessionRefHolder = sessionRefHolder;
            _requestFilters = requestFilters;
            _pipelineConfiguration = pipelineConfiguration;
            _clientFactory = clientFactory;
            _packetHandler = packetHandler;
            _disconnectHandler = disconnectHandler;
            _logger = logger;
            _logLanguage = logLanguage;
        }

        /// <summary>
        /// Creates a pipeline filter.
        /// </summary>
        /// <returns>A configured pipeline filter.</returns>
        IPipelineFilter<NosPackageInfo> IPipelineFilterFactory<NosPackageInfo>.Create()
        {
            return new PipelineFilter(_decoder, _sessionRefHolder, _requestFilters, _pipelineConfiguration.UseDelimiter);
        }

        /// <summary>
        /// Handles a session connection event.
        /// </summary>
        /// <param name="session">The connected session.</param>
        public void OnSessionConnected(IAppSession session)
        {
            var client = _clientFactory();
            var channel = new NetworkChannel(session);
            client.RegisterChannel(channel);
            _clientsBySession[session.SessionID] = (client, channel);
        }

        /// <summary>
        /// Handles a session disconnection event.
        /// </summary>
        /// <param name="session">The disconnected session.</param>
        public void OnSessionClosed(IAppSession session)
        {
            try
            {
                if (_clientsBySession.TryRemove(session.SessionID, out var closed))
                {
                    _disconnectHandler?.Invoke(closed.Client);
                }
            }
            finally
            {
                _sessionRefHolder.TryRemove(session.SessionID, out _);
                NetworkClientRegistry.Unregister(session.SessionID);
            }
        }

        /// <summary>
        /// Handles an incoming packet.
        /// </summary>
        /// <param name="session">The session that received the packet.</param>
        /// <param name="package">The received package.</param>
        /// <returns>A task that completes once the packet handler has finished with the packet.</returns>
        public Task HandlePackageAsync(IAppSession session, NosPackageInfo package)
        {
            var known = _clientsBySession.TryGetValue(session.SessionID, out var connected);
            if (known && !connected.Channel.IsDisconnected)
            {
                return _packetHandler(package, connected.Client);
            }

            if (_logger != null && _logLanguage != null)
            {
                if (known || session.State == SessionState.Closed || session.Connection is { } connection
                    && (connection.IsClosed || connection.ConnectionToken.IsCancellationRequested))
                {
                    _logger.LogDebug(_logLanguage[LogLanguageKey.PACKET_ON_CLOSED_SESSION], session.SessionID);
                }
                else
                {
                    _logger.LogWarning(_logLanguage[LogLanguageKey.ERROR_SESSIONID], session.SessionID);
                }
            }

            return Task.CompletedTask;
        }
    }
}