//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SuperSocket.Connection;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class NetworkChannelTests
    {
        private readonly Mock<IAppSession> _session = new();
        private readonly List<byte[]> _writes = [];

        public NetworkChannelTests()
        {
            _session.SetupGet(s => s.State).Returns(SessionState.Connected);
            _session.Setup(s => s.SendAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Returns((ReadOnlyMemory<byte> data, CancellationToken _) =>
                {
                    lock (_writes)
                    {
                        _writes.Add(data.ToArray());
                    }

                    return ValueTask.CompletedTask;
                });
        }

        private byte[][] Writes
        {
            get
            {
                lock (_writes)
                {
                    return _writes.ToArray();
                }
            }
        }

        private static async Task UntilAsync(Func<bool> condition)
        {
            for (var waited = Stopwatch.StartNew(); !condition() && waited.Elapsed < TimeSpan.FromSeconds(10);)
            {
                await Task.Delay(5);
            }

            Assert.IsTrue(condition());
        }

        [TestMethod]
        public async Task AChannelWhoseOutputHasEndedCountsAsClosed()
        {
            _session.Setup(s => s.SendAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Throws(new InvalidOperationException("Writing is not allowed after writer was completed."));
            var channel = new NetworkChannel(_session.Object);
            Assert.IsFalse(channel.IsClosed);

            await channel.SendAsync(new byte[] { 1 });

            await UntilAsync(() => channel.IsClosed);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await channel.SendAsync(new byte[] { 2 }));
        }

        [TestMethod]
        public async Task ABurstGoesOutInOrderAndInFewWrites()
        {
            var channel = new NetworkChannel(_session.Object);
            var sent = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();

            foreach (var packet in sent)
            {
                await channel.SendAsync(new[] { packet });
            }

            await UntilAsync(() => Writes.Sum(w => w.Length) == sent.Length);
            CollectionAssert.AreEqual(sent, Writes.SelectMany(w => w).ToArray());
            Assert.IsLessThan(sent.Length / 4, Writes.Length);
        }

        [TestMethod]
        public async Task SendingDoesNotWaitForAClientThatTakesNothing()
        {
            _session.Setup(s => s.SendAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Returns(new ValueTask(new TaskCompletionSource().Task));
            var channel = new NetworkChannel(_session.Object);

            for (var i = 0; i < 100; i++)
            {
                Assert.IsTrue(channel.SendAsync(new byte[1024]).IsCompletedSuccessfully);
            }

            await Task.Yield();
            Assert.IsFalse(channel.IsClosed);
        }

        [TestMethod]
        public async Task AClientFarBehindIsDisconnected()
        {
            _session.Setup(s => s.SendAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Returns(new ValueTask(new TaskCompletionSource().Task));
            var closed = new TaskCompletionSource();
            _session.Setup(s => s.CloseAsync(It.IsAny<CloseReason>())).Returns(() =>
            {
                closed.TrySetResult();
                return ValueTask.CompletedTask;
            });
            var channel = new NetworkChannel(_session.Object);

            for (var i = 0; i < 5; i++)
            {
                await channel.SendAsync(new byte[1024 * 1024]);
            }

            Assert.IsTrue(channel.IsClosed);
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(1));
        }

        [TestMethod]
        public async Task WhatWasSentBeforeADisconnectionStillGoesOut()
        {
            var writtenAtClose = new TaskCompletionSource<int>();
            _session.Setup(s => s.CloseAsync(It.IsAny<CloseReason>())).Returns(() =>
            {
                writtenAtClose.TrySetResult(Writes.Sum(w => w.Length));
                return ValueTask.CompletedTask;
            });
            var channel = new NetworkChannel(_session.Object);

            for (var i = 0; i < 50; i++)
            {
                await channel.SendAsync(new byte[1000]);
            }

            await channel.DisconnectAsync();

            Assert.IsTrue(channel.IsClosed);
            Assert.AreEqual(50_000, await writtenAtClose.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }
}
