//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using SuperSocket.Connection;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Middleware;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking
{
    // SuperSocket's own idle cleaner reads its timer after Shutdown has cleared it, and the
    // resulting exception on a thread-pool thread ends the process.
    internal sealed class IdleSessionCloser(TimeSpan idleTimeout) : MiddlewareBase
    {
        private readonly ConcurrentDictionary<string, IAppSession> _sessions = new();
        private readonly CancellationTokenSource _stopping = new();

        public override void Start(IServer server) => _ = SweepAsync(_stopping.Token);

        public override void Shutdown(IServer server) => _stopping.Cancel();

        public override ValueTask<bool> RegisterSession(IAppSession session)
        {
            _sessions[session.SessionID] = session;
            return new ValueTask<bool>(true);
        }

        public override ValueTask<bool> UnRegisterSession(IAppSession session)
        {
            _sessions.TryRemove(session.SessionID, out _);
            return new ValueTask<bool>(true);
        }

        private async Task SweepAsync(CancellationToken stopping)
        {
            using var timer = new PeriodicTimer(idleTimeout / 5);
            try
            {
                while (await timer.WaitForNextTickAsync(stopping))
                {
                    // LastActiveTime is stamped by SuperSocket from the system clock, so only that clock compares with it.
#pragma warning disable NosCoreDateTimeNow
                    var cutoff = DateTimeOffset.Now - idleTimeout;
#pragma warning restore NosCoreDateTimeNow
                    foreach (var session in _sessions.Values)
                    {
                        if (session.LastActiveTime > cutoff)
                        {
                            continue;
                        }

                        try
                        {
                            await session.CloseAsync(CloseReason.TimeOut);
                        }
                        catch (Exception)
                        {
                            // A session already closing on its own needs nothing more from here.
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
