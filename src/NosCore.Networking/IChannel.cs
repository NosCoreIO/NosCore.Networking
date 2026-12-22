//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Threading.Tasks;

namespace NosCore.Networking
{
    /// <summary>
    /// Defines a communication channel for network operations.
    /// </summary>
    public interface IChannel
    {
        /// <summary>
        /// Gets the unique identifier for this channel.
        /// </summary>
        string Id { get; }

        /// <summary>
        /// Gets the remote peer's IP address as a string, or null if the
        /// underlying session has no routable endpoint yet.
        /// </summary>
        string? RemoteAddress { get; }

        /// <summary>
        /// Disconnects the channel asynchronously.
        /// </summary>
        /// <returns>A task that completes once the connection is closing, without waiting for it to end.</returns>
        Task DisconnectAsync();

        /// <summary>
        /// Sends data to the channel asynchronously.
        /// </summary>
        /// <param name="data">The data to send.</param>
        /// <returns>A task representing the asynchronous send operation.</returns>
        ValueTask SendAsync(ReadOnlyMemory<byte> data);

        /// <summary>
        /// Gets a value indicating whether the connection is already closed, so nothing can be sent on it.
        /// </summary>
        bool IsClosed => false;
    }
}
