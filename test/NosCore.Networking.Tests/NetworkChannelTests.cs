//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class NetworkChannelTests
    {
        [TestMethod]
        public async Task AChannelWhoseOutputHasEndedCountsAsClosed()
        {
            var session = new Mock<IAppSession>();
            session.Setup(s => s.SendAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Throws(new InvalidOperationException("Writing is not allowed after writer was completed."));
            session.SetupGet(s => s.State).Returns(SessionState.Connected);
            var channel = new NetworkChannel(session.Object);
            Assert.IsFalse(channel.IsClosed);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await channel.SendAsync(new byte[] { 1 }));

            Assert.IsTrue(channel.IsClosed);
        }
    }
}
