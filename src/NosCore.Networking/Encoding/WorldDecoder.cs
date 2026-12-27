//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionRef;
using NosCore.Packets;
using NosCore.Packets.Interfaces;
using NosCore.Shared.Enumerations;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Encoding
{
    /// <summary>
    /// Decodes packets from world server communication using region-specific decoding.
    /// </summary>
    public class WorldDecoder : IDecoder
    {
        private readonly IDeserializer _deserializer;
        private readonly ILogger<WorldDecoder> _logger;
        private readonly ISessionRefHolder _sessionRefHolder;
        private readonly ILogLanguageLocalizer<LogLanguageKey> _logLanguage;

        /// <summary>
        /// Initializes a new instance of the <see cref="WorldDecoder"/> class.
        /// </summary>
        /// <param name="deserializer">The packet deserializer.</param>
        /// <param name="logger">The logger instance.</param>
        /// <param name="sessionRefHolder">The session reference holder.</param>
        /// <param name="logLanguage">The localized log language provider.</param>
        public WorldDecoder(IDeserializer deserializer, ILogger<WorldDecoder> logger, ISessionRefHolder sessionRefHolder, ILogLanguageLocalizer<LogLanguageKey> logLanguage)
        {
            _deserializer = deserializer;
            _logger = logger;
            _sessionRefHolder = sessionRefHolder;
            _logLanguage = logLanguage;
        }

        private static string DecryptPrivate(string str, RegionType region)
        {
            var receiveData = new List<byte>();
            // Nibbles 1 to 14; the client packs byte 0xFF as 14 alongside the digits.
            byte[] table = { 0x20, 0x2D, 0x2E, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0xFF };
            int count;
            for (count = 0; count < str.Length; count++)
            {
                // A count byte without its high bit starts raw bytes; the client sends up to 0x7E at a time.
                if (str[count] < 0x80)
                {
                    // A run cut short keeps only the bytes that arrived.
                    var len = Math.Min(str[count], str.Length - count - 1);

                    for (var i = 0; i < len; i++)
                    {
                        count++;
                        receiveData.Add(unchecked((byte)(str[count] ^ 0xFF)));
                    }
                }
                else
                {
                    int len = str[count];
                    len &= 0x7F;

                    for (var i = 0; i < len; i++)
                    {
                        count++;
                        var highbyte = str.Length > count ? str[count] : 0;

                        highbyte &= 0xF0;
                        highbyte >>= 0x4;

                        var lowbyte = str.Length > count ? str[count] : 0;

                        lowbyte &= 0x0F;

                        if ((highbyte != 0x0) && (highbyte != 0xF))
                        {
                            receiveData.Add(table[highbyte - 1]);
                            i++;
                        }

                        if ((lowbyte != 0x0) && (lowbyte != 0xF))
                        {
                            receiveData.Add(table[lowbyte - 1]);
                        }
                    }
                }
            }

            return region.GetEncoding().GetString(receiveData.ToArray());
        }

        private static string DecryptCustomParameter(byte[] str, out byte[] endOfPacket)
        {
            endOfPacket = Array.Empty<byte>();
            try
            {
                var encryptedStringBuilder = new StringBuilder();
                for (var i = 1; i < str.Length; i++)
                {
                    if (Convert.ToChar(str[i]) == 0xE)
                    {
                        endOfPacket = str.Skip(i + 1).ToArray();
                        return encryptedStringBuilder.ToString();
                    }

                    var firstbyte = Convert.ToInt32(str[i] - 0xF);
                    var secondbyte = firstbyte;
                    secondbyte &= 0xF0;
                    firstbyte = Convert.ToInt32(firstbyte - secondbyte);
                    secondbyte >>= 0x4;

                    switch (secondbyte)
                    {
                        case 0:
                        case 1:
                            encryptedStringBuilder.Append(' ');
                            break;

                        case 2:
                            encryptedStringBuilder.Append('-');
                            break;

                        case 3:
                            encryptedStringBuilder.Append('.');
                            break;

                        default:
                            secondbyte += 0x2C;
                            encryptedStringBuilder.Append(Convert.ToChar(secondbyte));
                            break;
                    }

                    switch (firstbyte)
                    {
                        case 0:

                        case 1:
                            encryptedStringBuilder.Append(' ');
                            break;

                        case 2:
                            encryptedStringBuilder.Append('-');
                            break;

                        case 3:
                            encryptedStringBuilder.Append('.');
                            break;

                        default:
                            firstbyte += 0x2C;
                            encryptedStringBuilder.Append(Convert.ToChar(firstbyte));
                            break;
                    }
                }

                return encryptedStringBuilder.ToString();
            }
            catch (OverflowException)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Decodes a byte span into a collection of packets using world server decoding.
        /// </summary>
        /// <param name="clientSessionId">The client session identifier.</param>
        /// <param name="message">The byte span containing the encoded packet data.</param>
        /// <returns>A collection of decoded packets.</returns>
        public IEnumerable<IPacket> Decode(string clientSessionId, Span<byte> message)
        {
            if (!_sessionRefHolder.TryGetValue(clientSessionId, out var mapper))
            {
                return Enumerable.Empty<IPacket>();
            }

            var continueToDecode = true;
            var temp = new List<IPacket>();
            var region = mapper.RegionType;
            var sessionId = mapper.SessionId;
            var str = message.ToArray();
            if (sessionId == 0)
            {
                if (_deserializer.Deserialize(DecryptCustomParameter(str, out var endofPacket)) is not UnresolvedPacket pack)
                {
                    throw new ArgumentNullException(nameof(clientSessionId));
                }

                if (!int.TryParse(pack.Header, out sessionId))
                {
                    _logger.LogWarning(_logLanguage[LogLanguageKey.ERROR_SESSIONID], mapper.SessionId);
                    return Enumerable.Empty<IPacket>();
                }

                mapper.SessionId = sessionId;
                _logger.LogInformation(_logLanguage[LogLanguageKey.CLIENT_CONNECTED], mapper.SessionId);
                temp.Add(pack);
                if (endofPacket.Length == 0)
                {
                    continueToDecode = false;
                }

                str = endofPacket;
            }

            if (continueToDecode)
            {
                var sessionKey = sessionId & 0xFF;
                var sessionNumber = unchecked((byte)(sessionId >> 6));
                sessionNumber &= 0xFF;
                sessionNumber &= unchecked((byte)0x80000003);

                var key = unchecked((byte)(sessionKey + 0x40));
                var encryptedString = string.Create(str.Length, (str, key, sessionNumber), static (chars, state) =>
                {
                    for (var i = 0; i < chars.Length; i++)
                    {
                        var character = state.str[i];
                        chars[i] = (char)(state.sessionNumber switch
                        {
                            0 => unchecked((byte)(character - state.key)),
                            1 => unchecked((byte)(character + state.key)),
                            2 => unchecked((byte)((character - state.key) ^ 0xC3)),
                            _ => unchecked((byte)((character + state.key) ^ 0xC3)),
                        });
                    }
                });

                temp.AddRange(encryptedString.Split((char)0xFF, StringSplitOptions.RemoveEmptyEntries).Select(p =>
                {
                    try
                    {
                        var decrypt = DecryptPrivate(p, region);
                        var packet = _deserializer.Deserialize(decrypt);
                        if (!packet.IsValid)
                        {
                            _logger.LogWarning(_logLanguage[LogLanguageKey.CORRUPTED_PACKET],
                                packet.Header, LoggedLine.WithoutSecrets(decrypt));
                        }

                        return packet;
                    }
#pragma warning disable CA1031 // Do not catch general exception types
                    catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
                    {
                        _logger.LogWarning(_logLanguage[LogLanguageKey.ERROR_DECODING],
                            LoggedLine.WithoutSecrets(ex.Data["Packet"]?.ToString()));
                        // The account name opening a session is a bare line, which may start like a packet.
                        var words = ex.Data["Packet"]?.ToString()?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
                        ushort? keepalive = ushort.TryParse(words.FirstOrDefault(), out var kpalive) ? kpalive : null;
                        return new UnresolvedPacket
                        { KeepAliveId = keepalive, Header = words.ElementAtOrDefault(keepalive == null ? 0 : 1) ?? "0" };
                    }
                }));
            }

            return temp;
        }
    }
}