//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NosCore.Networking.Filters;
using NosCore.Networking.Resource;
using NosCore.Shared.Configuration;
using NosCore.Shared.I18N;
using Serilog;
using SuperSocket.ProtoBase;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Middleware;
using SuperSocket.Server.Host;

namespace NosCore.Networking
{
    /// <summary>
    /// Manages the network server lifecycle and handles incoming client connections.
    /// </summary>
    public class NetworkManager
    {
        private readonly IOptions<ServerConfiguration> _configuration;
        private readonly ILogger<NetworkManager> _logger;
        private readonly ILogLanguageLocalizer<LogLanguageKey> _logLanguage;
        private readonly PipelineFactory _pipelineFactory;

        /// <summary>
        /// Initializes a new instance of the <see cref="NetworkManager"/> class.
        /// </summary>
        /// <param name="configuration">The server configuration options.</param>
        /// <param name="pipelineFactory">Factory for creating pipeline filters.</param>
        /// <param name="logger">The logger instance.</param>
        /// <param name="logLanguage">The localized log language provider.</param>
        public NetworkManager(IOptions<ServerConfiguration> configuration,
            PipelineFactory pipelineFactory, ILogger<NetworkManager> logger, ILogLanguageLocalizer<LogLanguageKey> logLanguage)
        {
            _configuration = configuration;
            _pipelineFactory = pipelineFactory;
            _logger = logger;
            _logLanguage = logLanguage;
        }

        // Left unset the queue holds a single connection, and players arriving together are dropped without a word.
        private const int PendingConnections = 512;

        // The client sends a packet at least every minute (every 10 s before the world, a pulse every 60 s in it),
        // so a connection silent for five minutes is gone or was never a client.
        /// <summary>
        /// How long a client may send nothing before the server closes its connection, whatever it is sent meanwhile.
        /// </summary>
        public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Starts the network server and keeps it listening until the process is asked to shut down.
        /// </summary>
        /// <returns>A task that completes once the server has stopped.</returns>
        public Task RunServerAsync() => RunServerAsync(CancellationToken.None);

        /// <summary>
        /// Starts the network server and keeps it listening until <paramref name="stoppingToken"/> is cancelled or the process is asked to shut down.
        /// </summary>
        /// <param name="stoppingToken">Stops the server when cancelled.</param>
        /// <returns>A task that completes once the server has stopped.</returns>
        public async Task RunServerAsync(CancellationToken stoppingToken)
        {
            try
            {
                var idleSessions = new IdleSessionCloser(IdleTimeout);
                using var host = SuperSocketHostBuilder.Create<NosPackageInfo, PipelineFilter>()
                    .UsePackageHandler(async (session, package) =>
                    {
                        idleSessions.Heard(session);
                        await _pipelineFactory.HandlePackageAsync(session, package);
                    })
                    .UseSessionHandler(
                        async session =>
                        {
                            _pipelineFactory.OnSessionConnected(session);
                            await Task.CompletedTask;
                        },
                        async (session, e) =>
                        {
                            _pipelineFactory.OnSessionClosed(session);
                            await Task.CompletedTask;
                        })
                    .ConfigureSuperSocket(options =>
                    {
                        options.Name = "NosCore";
                        options.Listeners = new List<ListenOptions>
                        {
                            new ListenOptions
                            {
                                Ip = "Any",
                                Port = _configuration.Value.Port,
                                BackLog = PendingConnections,
                                // A reply is often several small writes; batching them waits on the client's delayed ack.
                                NoDelay = true
                            }
                        };
                    })
                    .ConfigureLogging((context, logging) =>
                    {
                        logging.ClearProviders();
                        logging.AddSerilog();
                    })
                    .ConfigureServices((context, services) =>
                    {
                        services.AddSingleton<IPipelineFilterFactory<NosPackageInfo>>(_pipelineFactory);
                        services.AddSingleton<IMiddleware>(idleSessions);
                    })
                    .Build();

                await host.StartAsync(stoppingToken);
                _logger.LogInformation(_logLanguage[LogLanguageKey.LISTENING_PORT], _configuration.Value.Port);
                await host.WaitForShutdownAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Being asked to stop is the normal end of a server.
            }
            catch (Exception ex)
            {
                // A server whose port is taken has to stop: returning here left it running with no way in.
                _logger.LogError(ex, _logLanguage[LogLanguageKey.LISTENING_FAILED], _configuration.Value.Port);
                throw;
            }
        }
    }
}