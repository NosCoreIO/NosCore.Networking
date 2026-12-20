//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using NosCore.Networking.Extensions;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionRef;
using NosCore.Packets.Interfaces;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Encoding
{
    /// <summary>
    /// Encodes packets for login server communication using region-specific encoding.
    /// </summary>
    public class LoginEncoder : IEncoder
    {
        private readonly ILogger<LoginEncoder> _logger;
        private readonly ISerializer _serializer;
        private readonly ISessionRefHolder _sessionRefHolder;
        private readonly ILogLanguageLocalizer<LogLanguageKey> _logLanguage;

        /// <summary>
        /// Initializes a new instance of the <see cref="LoginEncoder"/> class.
        /// </summary>
        /// <param name="logger">The logger instance.</param>
        /// <param name="serializer">The packet serializer.</param>
        /// <param name="sessionRefHolder">The session reference holder.</param>
        /// <param name="logLanguage">The localized log language provider.</param>
        public LoginEncoder(ILogger<LoginEncoder> logger, ISerializer serializer, ISessionRefHolder sessionRefHolder, ILogLanguageLocalizer<LogLanguageKey> logLanguage)
        {
            _logger = logger;
            _serializer = serializer;
            _sessionRefHolder = sessionRefHolder;
            _logLanguage = logLanguage;
        }

        /// <summary>
        /// Encodes a collection of packets into a byte array using login server encoding.
        /// </summary>
        /// <param name="clientSessionId">The client session identifier.</param>
        /// <param name="packets">The packets to encode.</param>
        /// <returns>A byte array containing the encoded packet data.</returns>
        public byte[] Encode(string clientSessionId, IEnumerable<IPacket> packets)
        {
            try
            {
                return packets.SelectMany(packet =>
                {
                    var packetString = _serializer.Serialize(packet);
                    var tmp = _sessionRefHolder[clientSessionId].RegionType.GetEncoding().GetBytes($"{packetString} ");
                    // The client takes 15 off each byte and wraps, so 0xF1 and above wrap here too.
                    for (var i = 0; i < tmp.Length - 1; i++)
                    {
                        tmp[i] = unchecked((byte)(tmp[i] + 15));
                    }

                    tmp[^1] = 25;
                    return tmp.Length == 0 ? new byte[] { 0xFF } : tmp;
                }).ToArray();
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
            {
                _logger.LogError(ex, _logLanguage[LogLanguageKey.ENCODE_ERROR], ex.Message);
            }

            return Array.Empty<byte>();
        }
    }
}
