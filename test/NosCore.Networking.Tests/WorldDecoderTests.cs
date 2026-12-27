//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using NosCore.Networking.Encoding;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionRef;
using NosCore.Packets;
using NosCore.Packets.ClientPackets.CharacterSelectionScreen;
using NosCore.Packets.ClientPackets.Movement;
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

        private static readonly System.Text.Encoding Cp1250 = RegionType.PL.GetEncoding();
        private static readonly System.Text.Encoding Cp1252 = RegionType.EN.GetEncoding();

        private SessionsWithTraffic _sessions;
        private WorldDecoder _decoder;
        private UnresolvedPacket? _connectedPacket;

        public WorldDecoderTests()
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
        public void AConnectionAlreadyForgottenGivesNoPackets()
        {
            var packets = _decoder.Decode("closed", ClientCipher.Encrypt("6001 walk 10 12", ConnectedSession, Cp1252));

            Assert.IsEmpty(packets);
        }

        [TestMethod]
        public void AnAccountNamedLikeAPacketKeepsItsName()
        {
            var decoder = new WorldDecoder(new Deserializer([typeof(WalkPacket)]), NullLogger<WorldDecoder>.Instance,
                _sessions, new Mock<ILogLanguageLocalizer<LogLanguageKey>>().Object);

            var packet = decoder.Decode("connected", ClientCipher.Encrypt("6001 walk ORG 0", ConnectedSession, Cp1252)).Single();

            Assert.IsInstanceOfType<UnresolvedPacket>(packet);
            Assert.AreEqual("walk", packet.Header);
            Assert.AreEqual((ushort)6001, packet.KeepAliveId);
        }

        [TestMethod]
        [DataRow("6001 Char_DEL x SECRET", "Char_DEL", false)]
        [DataRow("6001 walk ORG SECRET", "walk", true)]
        public void AnUnreadableLineIsLoggedWithoutItsPassword(string line, string header, bool isShown)
        {
            var log = new RecordingLogger<WorldDecoder>();
            var decoder = new WorldDecoder(new Deserializer([typeof(WalkPacket), typeof(CharacterDeletePacket)]), log,
                _sessions, LogLanguageTemplates.Create());

            _ = decoder.Decode("connected", ClientCipher.Encrypt(line, ConnectedSession, Cp1252)).ToList();

            Assert.IsTrue(log.Lines.Any(l => l.Contains(header, StringComparison.Ordinal)));
            Assert.AreEqual(isShown, log.Lines.Any(l => l.Contains("SECRET", StringComparison.Ordinal)));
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
                ClientCipher.Packed("6001 ", Cp1252), ClientCipher.Raw("walk", Cp1252), ClientCipher.Packed(" 10.5 -12", Cp1252));

            var packet = (UnresolvedPacket)_decoder.Decode("connected", frame).Single();

            Assert.AreEqual((ushort)6001, packet.KeepAliveId);
            Assert.AreEqual("walk", packet.Header);
            Assert.AreEqual("10.5 -12", packet.Body);
        }

        [TestMethod]
        public void AByteFFPackedWithTheNumbersDecodesAsItsLetter()
        {
            var cp1251 = RegionType.RU.GetEncoding();
            _sessions["russian"] = new RegionTypeMapping(ConnectedSession, RegionType.RU);
            var frame = ClientCipher.Frame(ConnectedSession,
                ClientCipher.Packed("6001 ", cp1251), ClientCipher.Raw("say", cp1251), ClientCipher.Packed(" я", cp1251));

            var packet = (UnresolvedPacket)_decoder.Decode("russian", frame).Single();

            Assert.AreEqual("я", packet.Body);
        }

        [TestMethod]
        public void RawRunsLongerThan0x7AFromTheClientDecode()
        {
            var text = new string('a', 300);

            var packet = (UnresolvedPacket)_decoder.Decode("connected",
                ClientCipher.Encrypt($"6001 say {text}", ConnectedSession, Cp1252)).Single();

            Assert.AreEqual(text, packet.Body);
        }

        // The client's own frame for "6001 say ÿ" in session 2: its packer sends byte 0xFF as nibble 14.
        [TestMethod]
        public void TheClientsFrameWithByteFFDecodes()
        {
            var packet = (UnresolvedPacket)_decoder.Decode("connected", Convert.FromHexString("c7e6875245cee0c8c46041")).Single();

            Assert.AreEqual("ÿ", packet.Body);
        }

        // The client's own frame for "6001 say " and 123 a's in session 2: one raw count of 0x7B.
        [TestMethod]
        public void TheClientsFrameWith123RawBytesDecodes()
        {
            var frame = Convert.FromHexString("c7e6875245cee0c8c352bd")
                .Concat(Enumerable.Repeat((byte)0xE0, 123)).Append((byte)0x41).ToArray();

            var packet = (UnresolvedPacket)_decoder.Decode("connected", frame).Single();

            Assert.AreEqual(new string('a', 123), packet.Body);
        }

        [TestMethod]
        public void ARawRunCutShortKeepsOnlyTheBytesThatArrived()
        {
            var frame = ClientCipher.Frame(ConnectedSession,
                ClientCipher.Raw("6001 say hi", Cp1252), new byte[] { 0x05, 'a' ^ 0xFF });

            var packet = (UnresolvedPacket)_decoder.Decode("connected", frame).Single();

            Assert.AreEqual("hia", packet.Body);
        }

        [TestMethod]
        public void AQuarterMegabyteFrameDecodesQuickly()
        {
            var text = new string('a', 256 * 1024);
            var frame = ClientCipher.Encrypt($"6001 say {text}", ConnectedSession, Cp1252);
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var packet = (UnresolvedPacket)_decoder.Decode("connected", frame).Single();

            Assert.AreEqual(text.Length, packet.Body?.Length);
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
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
        public void APacketThatCannotBeReadKeepsItsHeaderAndKeepAlive()
        {
            var deserializer = new Mock<IDeserializer>();
            var failure = new InvalidOperationException();
            failure.Data["Packet"] = "6001 walk x";
            deserializer.Setup(d => d.Deserialize(It.IsAny<string>())).Throws(failure);
            var decoder = new WorldDecoder(deserializer.Object, NullLogger<WorldDecoder>.Instance, _sessions,
                new Mock<ILogLanguageLocalizer<LogLanguageKey>>().Object);

            var packet = decoder.Decode("connected", ClientCipher.Encrypt("6001 walk x", ConnectedSession, Cp1252)).Single();

            Assert.AreEqual("walk", packet.Header);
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
            logger.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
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
                    LetTheOtherConnectionIn(key);
                    return base[key];
                }
                set => base[key] = value;
            }

            bool IDictionary<string, RegionTypeMapping>.TryGetValue(string key, [MaybeNullWhen(false)] out RegionTypeMapping value)
            {
                LetTheOtherConnectionIn(key);
                return base.TryGetValue(key, out value);
            }

            private void LetTheOtherConnectionIn(string key)
            {
                if (key == _key)
                {
                    _otherConnection?.Invoke();
                }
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

            public static byte[] Encrypt(string packet, int session, System.Text.Encoding codePage) =>
                Frame(session, Raw(packet, codePage));

            // Bytes XORed with 0xFF, up to 0x7E behind each count byte.
            public static byte[] Raw(string text, System.Text.Encoding codePage) =>
                codePage.GetBytes(text).Chunk(0x7E)
                    .SelectMany(chunk => chunk.Select(b => (byte)(b ^ 0xFF)).Prepend((byte)chunk.Length)).ToArray();

            // Bytes from " -.0123456789" and 0xFF as nibbles 1 to 14, two to a byte, behind a count with its high bit set.
            public static byte[] Packed(string text, System.Text.Encoding codePage)
            {
                var alphabet = Cp1252.GetBytes(" -.0123456789").Append((byte)0xFF).ToList();
                var nibbles = codePage.GetBytes(text).Select(b => alphabet.IndexOf(b) + 1).ToArray();
                var packed = new List<byte> { (byte)(0x80 | nibbles.Length) };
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
