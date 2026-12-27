//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using NosCore.Networking.Encoding;
using NosCore.Networking.Encoding.Filter;
using NosCore.Networking.Filters;
using NosCore.Networking.SessionRef;
using NosCore.Packets.Interfaces;
using NosCore.Shared.Enumerations;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class PipelineFilterTests
    {
        private const string Session = "session";
        private const byte FirstFrameEnd = 0x0E;

        private SessionRefHolder _sessions;
        private RecordingDecoder _decoder;
        private Mock<IAppSession> _appSession;

        public PipelineFilterTests()
        {
            _sessions = new SessionRefHolder();
            _decoder = new RecordingDecoder();
            _appSession = new Mock<IAppSession>();
            _appSession.SetupGet(s => s.SessionID).Returns(Session);
            _appSession.SetupGet(s => s.RemoteEndPoint).Returns(new IPEndPoint(IPAddress.Loopback, 4000));
        }

        private PipelineFilter Filter(bool useDelimiter, params IRequestFilter[] requestFilters) =>
            new(_decoder, _sessions, requestFilters, useDelimiter) { Context = _appSession.Object };

        private static (NosPackageInfo? Package, long Left) Run(PipelineFilter filter, params byte[] bytes)
        {
            var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(bytes));
            var package = filter.Filter(ref reader);
            return (package, reader.Remaining);
        }

        [TestMethod]
        public void NothingToReadGivesNoPackage()
        {
            var (package, _) = Run(Filter(true));

            Assert.IsNull(package);
            Assert.IsEmpty(_decoder.Frames);
        }

        [TestMethod]
        public void AnUnknownConnectionStartsWithoutASessionInEnglish()
        {
            Run(Filter(true), 1, 2, FirstFrameEnd);

            Assert.AreEqual(0, _sessions[Session].SessionId);
            Assert.AreEqual(RegionType.EN, _sessions[Session].RegionType);
        }

        [TestMethod]
        public void AKnownConnectionKeepsItsSession()
        {
            _sessions[Session] = new RegionTypeMapping(70, RegionType.FR);

            Run(Filter(true), 1, 2, FrameDelimiter.GetDelimiter(70));

            Assert.AreEqual(70, _sessions[Session].SessionId);
            Assert.AreEqual(RegionType.FR, _sessions[Session].RegionType);
        }

        [TestMethod]
        public void AFrameWithoutItsEndWaitsForMoreBytes()
        {
            var (package, left) = Run(Filter(true), 1, 2, 3);

            Assert.IsNull(package);
            Assert.AreEqual(3, left);
            Assert.IsEmpty(_decoder.Frames);
        }

        [TestMethod]
        public void OnlyTheFirstFrameIsDecodedAndTheRestIsLeftForTheNextRead()
        {
            var filter = Filter(true);

            var (package, left) = Run(filter, 1, 2, FirstFrameEnd, 4, 5);

            Assert.IsNotNull(package);
            Assert.AreEqual(2, left);
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, _decoder.Frames.Single());
            Assert.AreEqual(Session, _decoder.Sessions.Single());
        }

        [TestMethod]
        public void TheFrameEndFollowsTheSessionOnceItIsKnown()
        {
            _sessions[Session] = new RegionTypeMapping(70, RegionType.EN);
            var end = FrameDelimiter.GetDelimiter(70);
            Assert.AreNotEqual(FirstFrameEnd, end);

            var (package, left) = Run(Filter(true), 1, FirstFrameEnd, 3, end);

            Assert.IsNotNull(package);
            Assert.AreEqual(0, left);
            CollectionAssert.AreEqual(new byte[] { 1, FirstFrameEnd, 3 }, _decoder.Frames.Single());
        }

        [TestMethod]
        public void WithoutADelimiterEverythingReadIsOneFrame()
        {
            var (package, left) = Run(Filter(false), 1, FirstFrameEnd, 3);

            Assert.IsNotNull(package);
            Assert.AreEqual(0, left);
            CollectionAssert.AreEqual(new byte[] { 1, FirstFrameEnd, 3 }, _decoder.Frames.Single());
        }

        [TestMethod]
        public void TheDecodedPacketsComeBackInThePackage()
        {
            var packet = new Mock<IPacket>().Object;
            _decoder.Result = [packet];

            var (package, _) = Run(Filter(false), 1);

            Assert.AreSame(packet, package?.Packets.Single());
        }

        [TestMethod]
        public void RequestFiltersRunInOrderOnTheFrame()
        {
            var (package, _) = Run(Filter(false, new Appending(7), new Appending(8)), 1);

            Assert.IsNotNull(package);
            CollectionAssert.AreEqual(new byte[] { 1, 7, 8 }, _decoder.Frames.Single());
        }

        [TestMethod]
        public void AFrameARequestFilterDropsIsNotDecoded()
        {
            var after = new Appending(8);

            var (package, left) = Run(Filter(false, new Dropping(), after), 1);

            Assert.IsNull(package);
            Assert.AreEqual(0, left);
            Assert.IsEmpty(_decoder.Frames);
            Assert.AreEqual(0, after.Calls);
        }

        [TestMethod]
        public void AConnectionWithoutAnAddressIsNotDecodedWhenThereAreRequestFilters()
        {
            _appSession = new Mock<IAppSession>();
            _appSession.SetupGet(s => s.SessionID).Returns(Session);

            var (package, _) = Run(Filter(false, new Appending(7)), 1);

            Assert.IsNull(package);
            Assert.IsEmpty(_decoder.Frames);
        }

        [TestMethod]
        public void AConnectionThatLostItsIdIsNotDecoded()
        {
            _appSession = new Mock<IAppSession>();

            var (package, _) = Run(Filter(false), 1);

            Assert.IsNull(package);
            Assert.IsEmpty(_decoder.Frames);
        }

        [TestMethod]
        public void AConnectionClosingWhileItIsReadIsStillDecodedUnderItsOwnId()
        {
            _sessions[Session] = new RegionTypeMapping(70, RegionType.EN);
            _appSession.SetupSequence(s => s.SessionID).Returns(Session);

            Run(Filter(false), 1);

            Assert.AreEqual(Session, _decoder.Sessions.Single());
        }

        [TestMethod]
        public void AClosedConnectionIsNotRememberedAgain()
        {
            _appSession.SetupGet(s => s.State).Returns(SessionState.Closed);

            var (package, _) = Run(Filter(false), 1);

            Assert.IsNull(package);
            Assert.IsEmpty(_decoder.Frames);
            Assert.IsEmpty(_sessions);
        }

        [TestMethod]
        public void ResettingDropsTheNextFilter()
        {
            var filter = Filter(false);

            filter.Reset();

            Assert.IsNull(filter.NextFilter);
        }

        private sealed class RecordingDecoder : IDecoder
        {
            public List<byte[]> Frames { get; } = [];
            public List<string> Sessions { get; } = [];
            public IEnumerable<IPacket> Result { get; set; } = [];

            public IEnumerable<IPacket> Decode(string clientSessionId, Span<byte> message)
            {
                Sessions.Add(clientSessionId);
                Frames.Add(message.ToArray());
                return Result;
            }
        }

        private sealed class Appending(byte suffix) : IRequestFilter
        {
            public int Calls { get; private set; }

            public byte[]? Filter(EndPoint remoteEndPoint, Span<byte> message)
            {
                Calls++;
                return [.. message.ToArray(), suffix];
            }
        }

        private sealed class Dropping : IRequestFilter
        {
            public byte[]? Filter(EndPoint remoteEndPoint, Span<byte> message) => null;
        }
    }
}
