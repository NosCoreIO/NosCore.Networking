//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NosCore.Networking.SessionGroup;
using NosCore.Packets.Interfaces;

namespace NosCore.Networking
{
    /// <summary>
    /// Provides extension methods for broadcasting packets to <see cref="IBroadcastable"/> instances.
    /// </summary>
    public static class IBroadcastableExtension
    {
        /// <summary>
        /// Sends a single packet to all sessions in the broadcastable group.
        /// </summary>
        /// <param name="channelGroup">The broadcastable group to send the packet to.</param>
        /// <param name="packet">The packet to send.</param>
        /// <returns>A task representing the asynchronous send operation.</returns>
        public static Task SendPacketAsync(this IBroadcastable channelGroup, IPacket packet)
        {
            return channelGroup.SendPacketsAsync(new[] { packet });
        }

        /// <summary>
        /// Sends a single packet to matching sessions in the broadcastable group.
        /// </summary>
        /// <param name="channelGroup">The broadcastable group to send the packet to.</param>
        /// <param name="packet">The packet to send.</param>
        /// <param name="matcher">The session matcher to filter recipients.</param>
        /// <returns>A task representing the asynchronous send operation.</returns>
        public static Task SendPacketAsync(this IBroadcastable channelGroup, IPacket packet, ISessionMatcher matcher)
        {
            return channelGroup.SendPacketsAsync(new[] { packet }, matcher);
        }

        /// <summary>
        /// Sends multiple packets to matching sessions in the broadcastable group.
        /// </summary>
        /// <param name="channelGroup">The broadcastable group to send the packets to.</param>
        /// <param name="packets">The collection of packets to send.</param>
        /// <param name="matcher">The optional session matcher to filter recipients.</param>
        /// <returns>A task representing the asynchronous send operation.</returns>
        public static async Task SendPacketsAsync(this IBroadcastable channelGroup, IEnumerable<IPacket> packets,
            ISessionMatcher? matcher)
        {
            var packetDefinitions = NonNullCopy(packets);
            if (packetDefinitions.Length == 0)
            {
                return;
            }

            foreach (var packet in packetDefinitions)
            {
                channelGroup.LastPackets.Enqueue(packet);
            }

            while (channelGroup.LastPackets.Count > channelGroup.MaxPacketsBuffer)
            {
                channelGroup.LastPackets.TryDequeue(out _);
            }

            if (channelGroup.Sessions is null)
            {
                return;
            }

            if (matcher == null)
            {
                await channelGroup.Sessions.Broadcast(packetDefinitions);
            }
            else
            {
                await channelGroup.Sessions.Broadcast(packetDefinitions, matcher);
            }
        }


        /// <summary>
        /// Sends multiple packets to all sessions in the broadcastable group.
        /// </summary>
        /// <param name="channelGroup">The broadcastable group to send the packets to.</param>
        /// <param name="packets">The collection of packets to send.</param>
        /// <returns>A task representing the asynchronous send operation.</returns>
        public static Task SendPacketsAsync(this IBroadcastable channelGroup, IEnumerable<IPacket> packets)
        {
            return channelGroup.SendPacketsAsync(packets, null);
        }

        // The sends may still read the array after the caller gets control back, so they get their own copy.
        private static IPacket[] NonNullCopy(IEnumerable<IPacket> packets)
        {
            if (packets is not IPacket[] array)
            {
                return packets.Where(c => c != null).ToArray();
            }

            var count = 0;
            foreach (var packet in array)
            {
                if (packet != null)
                {
                    count++;
                }
            }

            var copy = new IPacket[count];
            var next = 0;
            foreach (var packet in array)
            {
                if (packet != null)
                {
                    copy[next++] = packet;
                }
            }

            return copy;
        }
    }
}