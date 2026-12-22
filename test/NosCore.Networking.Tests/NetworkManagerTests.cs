//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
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

            var logLanguage = new Mock<ILogLanguageLocalizer<LogLanguageKey>>();
            logLanguage.Setup(l => l[It.IsAny<LogLanguageKey>()])
                .Returns((LogLanguageKey key) => new LocalizedString(key.ToString(), key.ToString()));
            var pipelineFactory = new PipelineFactory(new Mock<IDecoder>().Object, new Mock<ISessionRefHolder>().Object, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object, (_, _) => Task.CompletedTask);
            var manager = new NetworkManager(Options.Create(new ServerConfiguration { Port = port }), pipelineFactory,
                NullLogger<NetworkManager>.Instance, logLanguage.Object);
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
        public async Task AConnectionThatSendsNothingIsClosed()
        {
            await using var server = StartWithIdleTimeout(TimeSpan.FromSeconds(2));
            using var client = await ConnectedClientAsync(server.Port);

            var read = await client.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(15));

            Assert.AreEqual(0, read);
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

        private static RunningServer StartWithIdleTimeout(TimeSpan idle)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = (ushort)((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var logLanguage = new Mock<ILogLanguageLocalizer<LogLanguageKey>>();
            logLanguage.Setup(l => l[It.IsAny<LogLanguageKey>()])
                .Returns((LogLanguageKey key) => new LocalizedString(key.ToString(), key.ToString()));
            var pipelineFactory = new PipelineFactory(new NothingDecoded(), new SessionRefHolder(), [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object, (_, _) => Task.CompletedTask);
            var manager = new NetworkManager(Options.Create(new ServerConfiguration { Port = port }), pipelineFactory,
                NullLogger<NetworkManager>.Instance, logLanguage.Object) { IdleTimeout = idle };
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
