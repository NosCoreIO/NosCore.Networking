//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using NosCore.Networking.Encoding;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionRef;
using NosCore.Packets.Interfaces;
using NosCore.Shared.Configuration;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class NetworkManagerTests
    {
        [TestMethod]
        public async Task CancellingTheTokenStopsTheServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = (ushort)((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var pipelineFactory = new PipelineFactory(new Mock<IDecoder>().Object, new Mock<ISessionRefHolder>().Object, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object, (_, _) => Task.CompletedTask);
            var manager = new NetworkManager(Options.Create(new ServerConfiguration { Port = port }), pipelineFactory,
                NullLogger<NetworkManager>.Instance, LogLanguage());
            using var cts = new CancellationTokenSource();

            var running = manager.RunServerAsync(cts.Token);
            using (var ready = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                await ConnectAsync(port, ready.Token);
            }

            cts.Cancel();

            await running.WaitAsync(TimeSpan.FromSeconds(10));
            using var afterStop = new TcpClient();
            await Assert.ThrowsAsync<SocketException>(() => afterStop.ConnectAsync(IPAddress.Loopback, port));
        }

        [TestMethod]
        public async Task AServerWhosePortIsTakenFailsInsteadOfRunningWithoutOne()
        {
            using var holder = new TcpListener(IPAddress.Any, 0);
            holder.Start();
            var port = (ushort)((IPEndPoint)holder.LocalEndpoint).Port;
            var logger = new RecordingLogger<NetworkManager>();
            var pipelineFactory = new PipelineFactory(new Mock<IDecoder>().Object, new Mock<ISessionRefHolder>().Object, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object, (_, _) => Task.CompletedTask);
            var manager = new NetworkManager(Options.Create(new ServerConfiguration { Port = port }), pipelineFactory, logger, LogLanguageTemplates.Create());

            await Assert.ThrowsAsync<Exception>(() => manager.RunServerAsync().WaitAsync(TimeSpan.FromSeconds(10)));

            Assert.AreEqual($"The server could not listen on port {port}", logger.Lines.Single());
        }

        [TestMethod]
        public async Task AConnectionThatSendsNothingIsClosed()
        {
            await using var server = StartWithIdleTimeout(TimeSpan.FromSeconds(2));
            using var client = await ConnectedClientAsync(server.Port);

            var read = await client.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(15));

            Assert.AreEqual(0, read);
        }

        [TestMethod]
        public async Task AClientThatIsStillSentThingsButSendsNothingIsClosed()
        {
            var encoder = new Mock<IEncoder>();
            encoder.Setup(e => e.Encode(It.IsAny<string>(), It.IsAny<IEnumerable<IPacket>>())).Returns([0x30]);
            var connected = new TaskCompletionSource<NetworkClient>();
            var closed = new TaskCompletionSource();
            await using var server = Start(TimeSpan.FromSeconds(2), (_, _) => Task.CompletedTask, () =>
            {
                var player = new NetworkClient(NullLogger.Instance, LogLanguage(), encoder.Object);
                connected.TrySetResult(player);
                return player;
            }, _ => closed.TrySetResult());
            using var client = await ConnectedClientAsync(server.Port);
            var packet = Mock.Of<IPacket>(p => p.IsValid);
            var sentTo = await connected.Task.WaitAsync(TimeSpan.FromSeconds(10));

            for (var i = 0; i < 100 && !closed.Task.IsCompleted; i++)
            {
                await sentTo.SendPacketAsync(packet);
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }

            Assert.IsTrue(closed.Task.IsCompleted);
        }

        [TestMethod]
        public async Task AConnectionThatKeepsSendingStaysOpen()
        {
            await using var server = StartWithIdleTimeout(TimeSpan.FromSeconds(2));
            using var client = await ConnectedClientAsync(server.Port);
            var closed = client.GetStream().ReadAsync(new byte[1]).AsTask();

            for (var i = 0; i < 6; i++)
            {
                await client.GetStream().WriteAsync(new byte[] { 0x30 });
                await Task.Delay(TimeSpan.FromSeconds(1));
            }

            Assert.IsFalse(closed.IsCompleted);
        }

        [TestMethod]
        public async Task StoppingTheServerWhileItClosesIdleConnectionsLeavesTheProcessRunning()
        {
            for (var i = 0; i < 20; i++)
            {
                await using var server = StartWithIdleTimeout(TimeSpan.FromMilliseconds(50));
                using var client = await ConnectedClientAsync(server.Port);
                await Task.Delay(TimeSpan.FromMilliseconds(i * 5));
            }
        }

        [TestMethod]
        public async Task AHandlerCanDisconnectAClientThatKeepsSending()
        {
            var handling = new TaskCompletionSource();
            var flooded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource();
            await using var server = Start(TimeSpan.FromMinutes(5), async (_, client) =>
            {
                handling.TrySetResult();
                await flooded.Task;
                await client.DisconnectAsync();
            }, () => new NetworkClient(NullLogger.Instance, LogLanguage(), new Mock<IEncoder>().Object), _ => closed.TrySetResult());
            using var client = await ConnectedClientAsync(server.Port);

            await client.GetStream().WriteAsync(new byte[] { 0x30 });
            await handling.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // A write that stays pending means the server has stopped reading.
            var chunk = new byte[1024 * 1024];
            Task write;
            do
            {
                write = client.GetStream().WriteAsync(chunk).AsTask();
            } while (await Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(2))) == write);

            flooded.SetResult();

            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [TestMethod]
        public async Task PlayersConnectingAtTheSameMomentAllGetIn()
        {
            const int players = 200;
            var arrived = 0;
            var allArrived = new TaskCompletionSource();
            await using var server = Start(TimeSpan.FromMinutes(5), (_, _) => Task.CompletedTask, () =>
            {
                if (Interlocked.Increment(ref arrived) == players + 1)
                {
                    allArrived.TrySetResult();
                }

                return new Mock<INetworkClient>().Object;
            });
            using var first = await ConnectedClientAsync(server.Port);
            var clients = Enumerable.Range(0, players).Select(_ => new TcpClient()).ToList();

            try
            {
                await Task.WhenAll(clients.Select(c => c.ConnectAsync(IPAddress.Loopback, server.Port)));

                await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                clients.ForEach(c => c.Dispose());
            }
        }

        private static RunningServer StartWithIdleTimeout(TimeSpan idle) =>
            Start(idle, (_, _) => Task.CompletedTask, () => new Mock<INetworkClient>().Object);

        private static ILogLanguageLocalizer<LogLanguageKey> LogLanguage()
        {
            var logLanguage = new Mock<ILogLanguageLocalizer<LogLanguageKey>>();
            logLanguage.Setup(l => l[It.IsAny<LogLanguageKey>()])
                .Returns((LogLanguageKey key) => new LocalizedString(key.ToString(), key.ToString()));
            return logLanguage.Object;
        }

        private static RunningServer Start(TimeSpan idle, Func<NosPackageInfo, INetworkClient, Task> packetHandler,
            Func<INetworkClient> clientFactory, Action<INetworkClient>? disconnectHandler = null)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = (ushort)((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var pipelineFactory = new PipelineFactory(new NothingDecoded(), new SessionRefHolder(), [],
                new Mock<IPipelineConfiguration>().Object, clientFactory, packetHandler, disconnectHandler);
            var manager = new NetworkManager(Options.Create(new ServerConfiguration { Port = port }), pipelineFactory,
                NullLogger<NetworkManager>.Instance, LogLanguage()) { IdleTimeout = idle };
            var cts = new CancellationTokenSource();
            return new RunningServer(port, cts, manager.RunServerAsync(cts.Token));
        }

        private sealed record RunningServer(ushort Port, CancellationTokenSource Cancellation, Task Running) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Cancellation.CancelAsync();
                await Running.WaitAsync(TimeSpan.FromSeconds(10));
                Cancellation.Dispose();
            }
        }

        private static async Task<TcpClient> ConnectedClientAsync(ushort port)
        {
            using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                var client = new TcpClient();
                try
                {
                    await client.ConnectAsync(IPAddress.Loopback, port, ready.Token);
                    return client;
                }
                catch (SocketException)
                {
                    client.Dispose();
                    await Task.Delay(50, ready.Token);
                }
            }
        }

        private sealed class NothingDecoded : IDecoder
        {
            public IEnumerable<IPacket> Decode(string clientSessionId, Span<byte> message) => [];
        }

        private static async Task ConnectAsync(ushort port, CancellationToken cancellationToken)
        {
            while (true)
            {
                using var client = new TcpClient();
                try
                {
                    await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
                    return;
                }
                catch (SocketException)
                {
                    await Task.Delay(50, cancellationToken);
                }
            }
        }
    }
}
