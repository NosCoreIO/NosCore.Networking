//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using NosCore.Networking.Encoding;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionRef;
using NosCore.Packets;
using NosCore.Packets.Interfaces;
using NosCore.Shared.Enumerations;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class WorldDecoderTests
    {
        private const int ConnectedSession = 2;
        private const int ArrivingSession = 70;

        private static readonly System.Text.Encoding Cp1250 = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1250)!;
        private static readonly System.Text.Encoding Cp1252 = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

        private SessionsWithTraffic _sessions = null!;
        private WorldDecoder _decoder = null!;
        private UnresolvedPacket? _connectedPacket;

        [TestInitialize]
        public void Setup()
        {
            _sessions = new SessionsWithTraffic();
            _sessions["connected"] = new RegionTypeMapping(ConnectedSession, RegionType.EN);
            _sessions["arriving"] = new RegionTypeMapping(0, RegionType.PL);
            _decoder = new WorldDecoder(new Deserializer(Array.Empty<Type>()), NullLogger<WorldDecoder>.Instance,
                _sessions, new Mock<ILogLanguageLocalizer<LogLanguageKey>>().Object);

            // Every connection decodes through this one decoder, so another connection's packet can
            // land in the middle of the arriving one's decode.
            _sessions.OnLookup("arriving", () => _connectedPacket = (UnresolvedPacket)_decoder
                .Decode("connected", ClientCipher.Encrypt("6001 walk 10 12", ConnectedSession, Cp1252)).Single());
        }

        [TestMethod]
        public void AnArrivingConnectionKeepsItsSessionWhileAnotherIsDecoded()
        {
            _decoder.Decode("arriving", ClientCipher.SessionPacket("5000 70"));

            Assert.AreEqual(ArrivingSession, _sessions["arriving"].SessionId);
            Assert.AreEqual("walk", _connectedPacket?.Header);
        }

        [TestMethod]
        public void AnArrivingConnectionsTextKeepsItsRegionWhileAnotherIsDecoded()
        {
            // The chat line shares the session packet's frame, so it decodes after the other connection.
            var frame = ClientCipher.SessionPacket("5000 70")
                .Concat(ClientCipher.Encrypt("5001 say Zażółć gęślą jaźń", ArrivingSession, Cp1250)).ToArray();

            var packets = _decoder.Decode("arriving", frame);

            Assert.AreEqual("Zażółć gęślą jaźń", (packets.ElementAtOrDefault(1) as UnresolvedPacket)?.Body);
        }

        [TestMethod]
        [DataRow(2)]
        [DataRow(70)]
        [DataRow(130)]
        [DataRow(200)]
        public void EachSessionBandDecodes(int session)
        {
            _sessions["band"] = new RegionTypeMapping(session, RegionType.EN);

            var packet = _decoder.Decode("band", ClientCipher.Encrypt("6001 walk 10 12", session, Cp1252)).Single();

            Assert.AreEqual("walk", packet.Header);
            Assert.AreEqual((ushort)6001, packet.KeepAliveId);
        }

        [TestMethod]
        public void NumbersPackedTwoToAByteDecode()
        {
            var frame = ClientCipher.Frame(ConnectedSession,
                ClientCipher.Packed("6001 "), ClientCipher.Raw("walk", Cp1252), ClientCipher.Packed(" 10.5 -12n"));

            var packet = (UnresolvedPacket)_decoder.Decode("connected", frame).Single();

            Assert.AreEqual((ushort)6001, packet.KeepAliveId);
            Assert.AreEqual("walk", packet.Header);
            Assert.AreEqual("10.5 -12n", packet.Body);
        }

        [TestMethod]
        public void SeveralPacketsInOneFrameAllDecode()
        {
            var frame = ClientCipher.Encrypt("6001 walk 10 12", ConnectedSession, Cp1252)
                .Concat(ClientCipher.Encrypt("6002 rest 1", ConnectedSession, Cp1252)).ToArray();

            var headers = _decoder.Decode("connected", frame).Select(p => p.Header).ToArray();

            CollectionAssert.AreEqual(new[] { "walk", "rest" }, headers);
        }

        [TestMethod]
        public void ASessionPacketAloneInItsFrameIsTheOnlyPacket()
        {
            _sessions.OnLookup("none", () => { });

            var packets = _decoder.Decode("arriving", ClientCipher.SessionPacket("5000 70")).ToArray();

            Assert.AreEqual(1, packets.Length);
            Assert.AreEqual("70", packets[0].Header);
        }

        [TestMethod]
        public void ASessionPacketWithoutASessionNumberIsRefused()
        {
            _sessions.OnLookup("none", () => { });

            var packets = _decoder.Decode("arriving", ClientCipher.SessionPacket("5000 -"));

            Assert.IsFalse(packets.Any());
            Assert.AreEqual(0, _sessions["arriving"].SessionId);
        }

        [TestMethod]
        public void APacketThatCannotBeReadKeepsItsKeepAlive()
        {
            var deserializer = new Mock<IDeserializer>();
            var failure = new InvalidOperationException();
            failure.Data["Packet"] = "6001 walk x";
            deserializer.Setup(d => d.Deserialize(It.IsAny<string>())).Throws(failure);
            var decoder = new WorldDecoder(deserializer.Object, NullLogger<WorldDecoder>.Instance, _sessions,
                new Mock<ILogLanguageLocalizer<LogLanguageKey>>().Object);

            var packet = decoder.Decode("connected", ClientCipher.Encrypt("6001 walk x", ConnectedSession, Cp1252)).Single();

            Assert.AreEqual("0", packet.Header);
            Assert.AreEqual((ushort)6001, packet.KeepAliveId);
        }

        [TestMethod]
        public void AnInvalidPacketIsStillHandedOnAndLogged()
        {
            var invalid = new Mock<IPacket>();
            invalid.SetupGet(p => p.IsValid).Returns(false);
            var deserializer = new Mock<IDeserializer>();
            deserializer.Setup(d => d.Deserialize(It.IsAny<string>())).Returns(invalid.Object);
            var logger = new Mock<ILogger<WorldDecoder>>();
            var decoder = new WorldDecoder(deserializer.Object, logger.Object, _sessions,
                new Mock<ILogLanguageLocalizer<LogLanguageKey>>().Object);

            var packet = decoder.Decode("connected", ClientCipher.Encrypt("6001 walk x", ConnectedSession, Cp1252)).Single();

            Assert.AreSame(invalid.Object, packet);
            logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        // Runs another connection's decode whenever the decoder looks this connection's session up,
        // which Decode also does mid-decode, to store the session the client sent.
        private sealed class SessionsWithTraffic : SessionRefHolder, IDictionary<string, RegionTypeMapping>
        {
            private string? _key;
            private Action? _otherConnection;

            public void OnLookup(string key, Action otherConnection)
            {
                _key = key;
                _otherConnection = otherConnection;
            }

            RegionTypeMapping IDictionary<string, RegionTypeMapping>.this[string key]
            {
                get
                {
                    if (key == _key)
                    {
                        _otherConnection?.Invoke();
                    }

                    return base[key];
                }
                set => base[key] = value;
            }
        }

        // The client's half of the world cipher, which the decoder undoes.
        private static class ClientCipher
        {
            // "<keepalive> <session>", sent before the server knows the session.
            public static byte[] SessionPacket(string text)
            {
                var nibbles = text.Select(c => " -.0123456789".IndexOf(c) + 1).ToArray();
                var wire = new List<byte> { (byte)(((0x80 | text.Length) + 0x0F) & 0xFF) };
                for (var i = 0; i < nibbles.Length; i += 2)
                {
                    var low = i + 1 < nibbles.Length ? nibbles[i + 1] : 0;
                    wire.Add((byte)((((nibbles[i] << 4) | low) + 0x0F) & 0xFF));
                }

                wire.Add(0x0E);
                return wire.ToArray();
            }

            // One raw chunk, so packets up to 0x7A bytes.
            public static byte[] Encrypt(string packet, int session, System.Text.Encoding codePage) =>
                Frame(session, Raw(packet, codePage));

            // Bytes XORed with 0xFF, behind a count byte.
            public static byte[] Raw(string text, System.Text.Encoding codePage)
            {
                var plain = codePage.GetBytes(text);
                return new[] { (byte)plain.Length }.Concat(plain.Select(b => (byte)(b ^ 0xFF))).ToArray();
            }

            // Characters from " -.0123456789n" as nibbles, two to a byte, behind a count with its high bit set.
            public static byte[] Packed(string text)
            {
                var nibbles = text.Select(c => " -.0123456789n".IndexOf(c) + 1).ToArray();
                var packed = new List<byte> { (byte)(0x80 | text.Length) };
                for (var i = 0; i < nibbles.Length; i += 2)
                {
                    var low = i + 1 < nibbles.Length ? nibbles[i + 1] : 0;
                    packed.Add((byte)((nibbles[i] << 4) | low));
                }

                return packed.ToArray();
            }

            public static byte[] Frame(int session, params byte[][] chunks)
            {
                var packed = chunks.SelectMany(c => c).Append((byte)0xFF);
                var key = (session + 0x40) & 0xFF;
                return packed.Select(b => (byte)(((session >> 6) & 3) switch
                {
                    0 => b + key,
                    1 => b - key,
                    2 => (b ^ 0xC3) + key,
                    _ => (b ^ 0xC3) - key,
                } & 0xFF)).ToArray();
            }
        }
    }
}
