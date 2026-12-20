//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NosCore.Networking.Extensions;
using NosCore.Networking.SessionRef;
using NosCore.Packets.Interfaces;
using NosCore.Shared.Enumerations;

namespace NosCore.Networking.Encoding
{
    /// <summary>
    /// Encodes packets for world server communication using region-specific encoding.
    /// </summary>
    public class WorldEncoder : ISharedEncoder
    {
        private static readonly ConcurrentDictionary<RegionType, object> BoxedRegions = new();

        private readonly ISerializer _serializer;
        private readonly ISessionRefHolder _sessionRefHolder;

        /// <summary>
        /// Initializes a new instance of the <see cref="WorldEncoder"/> class.
        /// </summary>
        /// <param name="serializer">The packet serializer.</param>
        /// <param name="sessionRefHolder">The session reference holder.</param>
        public WorldEncoder(ISerializer serializer, ISessionRefHolder sessionRefHolder)
        {
            _serializer = serializer;
            _sessionRefHolder = sessionRefHolder;
        }

        /// <inheritdoc />
        public object EncodingOf(string clientSessionId) =>
            BoxedRegions.GetOrAdd(_sessionRefHolder[clientSessionId].RegionType, static region => region);

        /// <summary>
        /// Encodes a collection of packets into a byte array using world server encoding.
        /// </summary>
        /// <param name="clientSessionId">The client session identifier.</param>
        /// <param name="packets">The packets to encode.</param>
        /// <returns>A byte array containing the encoded packet data.</returns>
        public byte[] Encode(string clientSessionId, IEnumerable<IPacket> packets)
        {
            return packets.SelectMany(packet =>
            {
                var region = _sessionRefHolder[clientSessionId].RegionType.GetEncoding();
                var strBytes = region.GetBytes(_serializer.Serialize(packet)).AsSpan();
                var bytesLength = strBytes.Length;

                var encryptedData = new byte[bytesLength + (int)Math.Ceiling((decimal)bytesLength / 0x7E) + 1];

                var j = 0;
                for (var i = 0; i < bytesLength; i++)
                {
                    if (i % 0x7E == 0)
                    {
                        encryptedData[i + j] = (byte)(bytesLength - i > 0x7E ? 0x7E : bytesLength - i);
                        j++;
                    }

                    encryptedData[i + j] = (byte)~strBytes[i];
                }

                encryptedData[^1] = 0xFF;
                return encryptedData;
            }).ToArray();
        }
    }
}
