//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NosCore.Networking.Encoding;
using NosCore.Networking.Resource;
using NosCore.Packets.Attributes;
using NosCore.Packets.Interfaces;
using NosCore.Shared.I18N;

namespace NosCore.Networking
{
    /// <summary>
    /// Represents a network client that manages packet communication and handles session events.
    /// </summary>
    public class NetworkClient : INetworkClient
    {
        private const short MaxPacketsBuffer = 50;
        private readonly ILogger _logger;
        private readonly ILogLanguageLocalizer<LogLanguageKey> _logLanguage;
        private readonly IEncoder _encoder;
        private IChannel? _channel;
        private string _sessionKey = string.Empty;

        /// <summary>
        /// Initializes a new instance of the <see cref="NetworkClient"/> class.
        /// </summary>
        /// <param name="logger">The logger instance.</param>
        /// <param name="logLanguage">The localized log language provider.</param>
        /// <param name="encoder">The packet encoder.</param>
        public NetworkClient(ILogger logger, ILogLanguageLocalizer<LogLanguageKey> logLanguage, IEncoder encoder)
        {
            _logger = logger;
            _logLanguage = logLanguage;
            _encoder = encoder;
            LastPackets = new ConcurrentQueue<IPacket?>();
        }

        /// <summary>
        /// Gets the unique session key for this client (used for encoding/decoding).
        /// </summary>
        public string SessionKey => _sessionKey;

        /// <summary>
        /// Gets or sets a value indicating whether the client has selected a character.
        /// </summary>
        public bool HasSelectedCharacter { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the client is authenticated.
        /// </summary>
        public bool IsAuthenticated { get; set; }

        /// <summary>
        /// Gets or sets the unique session identifier for this client.
        /// </summary>
        public int SessionId { get; set; }

        /// <summary>
        /// Gets the queue of recently sent packets.
        /// </summary>
        public ConcurrentQueue<IPacket?> LastPackets { get; }

        /// <summary>
        /// Gets the communication channel associated with this client.
        /// </summary>
        public IChannel? Channel => _channel;

        /// <summary>
        /// Registers a channel with this network client.
        /// </summary>
        /// <param name="channel">The channel to register.</param>
        public void RegisterChannel(IChannel channel)
        {
            _channel = channel;
            _sessionKey = channel.Id;
            NetworkClientRegistry.Register(this);
        }

        /// <summary>
        /// Disconnects the client asynchronously.
        /// </summary>
        /// <returns>A task representing the asynchronous disconnect operation.</returns>
        public async Task DisconnectAsync()
        {
            _logger.LogInformation(_logLanguage[LogLanguageKey.FORCED_DISCONNECTION], SessionId);
            NetworkClientRegistry.Unregister(this);
            if (_channel != null)
            {
                await _channel.DisconnectAsync();
            }
        }

        /// <summary>
        /// Sends a single packet to the client asynchronously.
        /// </summary>
        /// <param name="packet">The packet to send.</param>
        /// <returns>A task representing the asynchronous send operation.</returns>
        public Task SendPacketAsync(IPacket? packet)
        {
            return SendPacketsAsync(new[] { packet });
        }

        /// <summary>
        /// Sends multiple packets to the client asynchronously.
        /// </summary>
        /// <param name="packets">The collection of packets to send.</param>
        /// <returns>A task representing the asynchronous send operation.</returns>
        public async Task SendPacketsAsync(IEnumerable<IPacket?> packets)
        {
            var packetList = packets.Where(c => c != null).Cast<IPacket>().ToList();
            if (packetList.Count == 0)
            {
                return;
            }

            LogInvalid(packetList);
            Remember(packetList);
            if (_channel == null)
            {
                return;
            }

            // A closed connection's session is already forgotten, so encoding for it fails.
            if (_channel.IsClosed)
            {
                _logger.LogDebug(_logLanguage[LogLanguageKey.SEND_ON_CLOSED_CONNECTION], SessionId);
                return;
            }

            byte[] bytes;
            try
            {
                bytes = _encoder.Encode(SessionKey, packetList);
            }
            catch (Exception) when (_channel.IsClosed)
            {
                _logger.LogDebug(_logLanguage[LogLanguageKey.SEND_ON_CLOSED_CONNECTION], SessionId);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, _logLanguage[LogLanguageKey.ENCODE_ERROR], SessionId);
                return;
            }

            await SendBytesAsync(_channel, bytes);
        }

        // One broadcast to many clients: the packets are checked by the first client only, and
        // clients whose encoder gives the same encoding share the encoded bytes.
        internal async Task SendBroadcastAsync(IReadOnlyList<IPacket> packets, bool check,
            ConcurrentDictionary<(IEncoder, object), byte[]> encoded)
        {
            if (check)
            {
                LogInvalid(packets);
            }

            Remember(packets);
            if (_channel == null)
            {
                return;
            }

            // A closed connection's session is already forgotten, so encoding for it fails.
            if (_channel.IsClosed)
            {
                _logger.LogDebug(_logLanguage[LogLanguageKey.SEND_ON_CLOSED_CONNECTION], SessionId);
                return;
            }

            byte[] bytes;
            try
            {
                bytes = _encoder is ISharedEncoder shared
                    ? encoded.GetOrAdd((_encoder, shared.EncodingOf(SessionKey)), _ => _encoder.Encode(SessionKey, packets))
                    : _encoder.Encode(SessionKey, packets);
            }
            catch (Exception) when (_channel.IsClosed)
            {
                _logger.LogDebug(_logLanguage[LogLanguageKey.SEND_ON_CLOSED_CONNECTION], SessionId);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, _logLanguage[LogLanguageKey.ENCODE_ERROR], SessionId);
                return;
            }

            await SendBytesAsync(_channel, bytes);
        }

        // A send racing a disconnection is expected, so it is not worth a warning.
        private async Task SendBytesAsync(IChannel channel, byte[] bytes)
        {
            if (channel.IsClosed)
            {
                _logger.LogDebug(_logLanguage[LogLanguageKey.SEND_ON_CLOSED_CONNECTION], SessionId);
                return;
            }

            try
            {
                await channel.SendAsync(new ReadOnlyMemory<byte>(bytes));
            }
            catch (Exception) when (channel.IsClosed)
            {
                _logger.LogDebug(_logLanguage[LogLanguageKey.SEND_ON_CLOSED_CONNECTION], SessionId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, _logLanguage[LogLanguageKey.SEND_ERROR], SessionId);
            }
        }

        private void Remember(IEnumerable<IPacket> packets)
        {
            foreach (var packet in packets)
            {
                LastPackets.Enqueue(packet);
            }

            while (LastPackets.Count > MaxPacketsBuffer)
            {
                LastPackets.TryDequeue(out _);
            }
        }

        private void LogInvalid(IEnumerable<IPacket> packets)
        {
            foreach (var packet in packets)
            {
                if (packet.IsValid)
                {
                    continue;
                }

                var packetType = packet.GetType();
                var header = packet.Header
                    ?? packetType.GetCustomAttribute<PacketHeaderAttribute>()?.Identification
                    ?? "?";
                var errors = string.Join("; ", packet.ValidationResult.Select(v =>
                {
                    var members = v.MemberNames.ToList();
                    if (members.Count == 0)
                    {
                        return v.ErrorMessage ?? "validation failed";
                    }
                    var rendered = string.Join(",", members.Select(m =>
                    {
                        var value = packetType.GetProperty(m)?.GetValue(packet);
                        return $"{m}={value ?? "null"}";
                    }));
                    return $"{rendered}: {v.ErrorMessage ?? "validation failed"}";
                }));
                _logger.LogError(_logLanguage[LogLanguageKey.SENDING_INVALID_PACKET], header, packetType.FullName, errors);
            }
        }
    }
}
