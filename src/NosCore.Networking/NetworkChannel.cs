//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Buffers;
using System.Net;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using SuperSocket.Connection;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking
{
    /// <summary>
    /// Represents a communication channel that wraps a SuperSocket session. What it sends waits in a queue of its own, so nobody waits for a slow client.
    /// </summary>
    public class NetworkChannel : IChannel
    {
        // The connection drops a client that takes nothing for 30 s. A crowded fight sends each player
        // around 50 KB/s, so only a client that is not reading gets this far behind.
        private const long MostBytesWaiting = 4 * 1024 * 1024;

        private const int LargestWrite = 32 * 1024;

        // The first packet leaves at once; the ones right behind it share the next write.
        private static readonly TimeSpan BetweenWrites = TimeSpan.FromMilliseconds(10);

        private static readonly TimeSpan LastPacketsTimeout = TimeSpan.FromSeconds(2);

        private readonly IAppSession _session;
        private readonly Channel<ReadOnlyMemory<byte>> _queue =
            Channel.CreateUnbounded<ReadOnlyMemory<byte>>(new UnboundedChannelOptions { SingleReader = true });
        private readonly Task _writing;
        private long _bytesWaiting;
        private volatile bool _ended;
        private volatile bool _disconnected;

        /// <summary>
        /// Initializes a new instance of the <see cref="NetworkChannel"/> class.
        /// </summary>
        /// <param name="session">The SuperSocket session to wrap.</param>
        public NetworkChannel(IAppSession session)
        {
            _session = session;
            _writing = WriteQueuedAsync();
        }

        /// <summary>
        /// Gets the unique identifier for this channel.
        /// </summary>
        public string Id => _session.SessionID;

        /// <summary>
        /// Gets the remote peer's IP address as a string, or null if the
        /// underlying session has no routable endpoint yet.
        /// </summary>
        public string? RemoteAddress => (_session.RemoteEndPoint as IPEndPoint)?.Address.ToString();

        /// <summary>
        /// Gets a value indicating whether the session or its connection is closed or closing.
        /// </summary>
        public bool IsClosed => _ended || _session.State == SessionState.Closed
            || _session.Connection is { } connection
            && (connection.IsClosed || connection.ConnectionToken.IsCancellationRequested);

        // The connection stays open a little longer for the last packets, but what the client still sends is not handled.
        internal bool IsDisconnected => _disconnected;

        /// <summary>
        /// Disconnects the channel asynchronously, once what was already sent has been written.
        /// </summary>
        /// <returns>A task that completes once the connection is closing, without waiting for it to end.</returns>
        public Task DisconnectAsync()
        {
            _disconnected = true;
            End();
            // The connection ends only once what it already read is handled, so a packet handler
            // that waited for it here would wait on itself.
            _ = CloseAsync(LastPacketsTimeout);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Queues data for the client and returns without waiting for it to be written.
        /// </summary>
        /// <param name="data">The data to send. It must not change afterwards.</param>
        /// <returns>A completed task.</returns>
        /// <exception cref="InvalidOperationException">The channel is closed.</exception>
        public ValueTask SendAsync(ReadOnlyMemory<byte> data)
        {
            var waiting = Interlocked.Add(ref _bytesWaiting, data.Length);
            if (!_queue.Writer.TryWrite(data))
            {
                throw new InvalidOperationException("The channel is closed.");
            }

            if (waiting > MostBytesWaiting)
            {
                End();
                _ = CloseAsync(TimeSpan.Zero);
            }

            return ValueTask.CompletedTask;
        }

        private void End()
        {
            _ended = true;
            _queue.Writer.TryComplete();
        }

        private async Task CloseAsync(TimeSpan lastPackets)
        {
            await Task.WhenAny(_writing, Task.Delay(lastPackets));
            await _session.CloseAsync(CloseReason.LocalClosing);
        }

        private async Task WriteQueuedAsync()
        {
            var write = new ArrayBufferWriter<byte>();
            try
            {
                while (await _queue.Reader.WaitToReadAsync())
                {
                    write.ResetWrittenCount();
                    while (write.WrittenCount < LargestWrite && _queue.Reader.TryRead(out var data))
                    {
                        write.Write(data.Span);
                    }

                    await _session.SendAsync(write.WrittenMemory);
                    Interlocked.Add(ref _bytesWaiting, -write.WrittenCount);
                    if (write.WrittenCount < LargestWrite)
                    {
                        await Task.Delay(BetweenWrites);
                    }
                }
            }
            catch (Exception)
            {
                // The connection no longer takes data, and it reports the reason itself. The session
                // only closes once what it already read is handled.
                End();
            }
        }
    }
}
