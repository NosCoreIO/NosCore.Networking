//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using SuperSocket.Connection;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Middleware;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking
{
    // SuperSocket's own idle cleaner reads its timer after Shutdown has cleared it, and the
    // resulting exception on a thread-pool thread ends the process. It also takes what the server
    // sends for activity, and a client that is gone without a goodbye is still sent things.
    internal sealed class IdleSessionCloser(TimeSpan idleTimeout) : MiddlewareBase
    {
        private readonly ConcurrentDictionary<string, Watched> _sessions = new();
        private readonly CancellationTokenSource _stopping = new();

        public override void Start(IServer server) => _ = SweepAsync(_stopping.Token);

        public override void Shutdown(IServer server) => _stopping.Cancel();

        public override ValueTask<bool> RegisterSession(IAppSession session)
        {
            _sessions[session.SessionID] = new Watched(session);
            return new ValueTask<bool>(true);
        }

        public override ValueTask<bool> UnRegisterSession(IAppSession session)
        {
            _sessions.TryRemove(session.SessionID, out _);
            return new ValueTask<bool>(true);
        }

        public void Heard(IAppSession session)
        {
            if (_sessions.TryGetValue(session.SessionID, out var watched))
            {
                watched.LastHeard = Stopwatch.GetTimestamp();
            }
        }

        private async Task SweepAsync(CancellationToken stopping)
        {
            using var timer = new PeriodicTimer(idleTimeout / 5);
            try
            {
                while (await timer.WaitForNextTickAsync(stopping))
                {
                    foreach (var watched in _sessions.Values)
                    {
                        if (Stopwatch.GetElapsedTime(watched.LastHeard) < idleTimeout)
                        {
                            continue;
                        }

                        // Closing waits for the packet in hand, which must not hold up the others.
                        _ = CloseAsync(watched.Session);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private static async Task CloseAsync(IAppSession session)
        {
            try
            {
                await session.CloseAsync(CloseReason.TimeOut);
            }
            catch (Exception)
            {
                // A session already closing on its own needs nothing more from here.
            }
        }

        private sealed class Watched(IAppSession session)
        {
            private long _lastHeard = Stopwatch.GetTimestamp();

            public IAppSession Session { get; } = session;

            public long LastHeard
            {
                get => Volatile.Read(ref _lastHeard);
                set => Volatile.Write(ref _lastHeard, value);
            }
        }
    }
}
