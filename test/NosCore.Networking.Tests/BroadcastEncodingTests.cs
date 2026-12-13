//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using NosCore.Networking.Encoding;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionGroup;
using NosCore.Networking.SessionRef;
using NosCore.Packets.Interfaces;
using NosCore.Shared.Enumerations;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class BroadcastEncodingTests
    {
        private readonly Mock<ISerializer> _serializer = new();
        private readonly SessionRefHolder _sessions = new();
        private readonly Dictionary<string, byte[]> _sent = new();
        private WorldEncoder _encoder;
        private ISessionGroup _group;

        public BroadcastEncodingTests()
        {
            _serializer.Setup(s => s.Serialize(It.IsAny<IPacket>())).Returns("abc 3 1 2 3 4");
            _encoder = new WorldEncoder(_serializer.Object, _sessions);
            _group = new SessionGroupFactory(NullLogger<SessionGroup.SessionGroup>.Instance,
                new Mock<ILogLanguageLocalizer<LogLanguageKey>>().Object).Create();
        }

        [TestMethod]
        public async Task ClientsOfOneRegionShareOneEncoding()
        {
            Join("a", RegionType.EN);
            Join("b", RegionType.EN);
            Join("c", RegionType.EN);

            await _group.Broadcast([Packet()]);

            _serializer.Verify(s => s.Serialize(It.IsAny<IPacket>()), Times.Once);
            Assert.AreEqual(3, _sent.Count);
            CollectionAssert.AreEqual(_sent["a"], _sent["c"]);
        }

        [TestMethod]
        public async Task EachRegionIsEncodedForItsOwnClients()
        {
            Join("a", RegionType.EN);
            Join("b", RegionType.FR);

            await _group.Broadcast([Packet()]);

            _serializer.Verify(s => s.Serialize(It.IsAny<IPacket>()), Times.Exactly(2));
            Assert.AreEqual(2, _sent.Count);
        }

        [TestMethod]
        public async Task OnlyOneClientChecksTheBroadcastPackets()
        {
            Join("a", RegionType.EN);
            Join("b", RegionType.EN);
            var packet = new Mock<IPacket>();
            packet.SetupGet(p => p.IsValid).Returns(true);

            await _group.Broadcast([packet.Object]);

            packet.VerifyGet(p => p.IsValid, Times.Once);
            Assert.AreEqual(2, _sent.Count);
        }

        [TestMethod]
        public async Task AClosedClientWhoseSessionIsGoneIsSkipped()
        {
            Join("a", RegionType.EN);
            Join("gone", RegionType.EN, closed: true);

            await _group.Broadcast([Packet()]);

            CollectionAssert.AreEquivalent(new[] { "a" }, _sent.Keys.ToArray());
        }

        private static IPacket Packet()
        {
            var packet = new Mock<IPacket>();
            packet.SetupGet(p => p.IsValid).Returns(true);
            return packet.Object;
        }

        private void Join(string key, RegionType region, bool closed = false)
        {
            if (!closed)
            {
                _sessions[key] = new RegionTypeMapping(1, region);
            }

            var channel = new Mock<IChannel>();
            channel.SetupGet(c => c.Id).Returns(key);
            channel.SetupGet(c => c.IsClosed).Returns(closed);
            channel.Setup(c => c.SendAsync(It.IsAny<ReadOnlyMemory<byte>>()))
                .Callback<ReadOnlyMemory<byte>>(data =>
                {
                    lock (_sent)
                    {
                        _sent[key] = data.ToArray();
                    }
                })
                .Returns(ValueTask.CompletedTask);
            var client = new NetworkClient(NullLogger.Instance, new Mock<ILogLanguageLocalizer<LogLanguageKey>>().Object, _encoder);
            client.RegisterChannel(channel.Object);
            _group.Add(client);
            NetworkClientRegistry.Unregister(client);
        }
    }
}
