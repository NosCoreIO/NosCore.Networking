//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System.Collections.Generic;
using NosCore.Packets.Interfaces;

namespace NosCore.Networking.Encoding
{
    // The bytes of one broadcast, kept per encoder and encoding so that clients sharing both reuse
    // them. A broadcast meets only a few encodings, so a short list beats a hash table.
    internal sealed class SharedEncodings
    {
        private readonly List<(IEncoder Encoder, object Encoding, byte[] Bytes)> _entries = new(2);

        public byte[] GetOrEncode(ISharedEncoder encoder, string sessionKey, IReadOnlyList<IPacket> packets)
        {
            var encoding = encoder.EncodingOf(sessionKey);
            lock (_entries)
            {
                foreach (var entry in _entries)
                {
                    if (ReferenceEquals(entry.Encoder, encoder) && Equals(entry.Encoding, encoding))
                    {
                        return entry.Bytes;
                    }
                }
            }

            var bytes = encoder.Encode(sessionKey, packets);
            lock (_entries)
            {
                _entries.Add((encoder, encoding, bytes));
            }

            return bytes;
        }
    }
}
