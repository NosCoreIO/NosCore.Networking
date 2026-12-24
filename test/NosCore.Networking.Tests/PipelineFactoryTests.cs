//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using NosCore.Networking.Encoding;
using NosCore.Networking.Resource;
using NosCore.Networking.SessionRef;
using NosCore.Shared.I18N;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Session;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class PipelineFactoryTests
    {
        private static (PipelineFactory Factory, IAppSession Session) Connect(System.Func<NosPackageInfo, INetworkClient, Task> handler)
        {
            var factory = new PipelineFactory(new Mock<IDecoder>().Object, new Mock<ISessionRefHolder>().Object, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object, handler);
            var session = new Mock<IAppSession>();
            session.SetupGet(s => s.SessionID).Returns("session");
            factory.OnSessionConnected(session.Object);
            return (factory, session.Object);
        }

        [TestMethod]
        public async Task HandlingAPacketWaitsForTheHandler()
        {
            var handled = new TaskCompletionSource();
            var (factory, session) = Connect((_, _) => handled.Task);

            var handling = factory.HandlePackageAsync(session, new NosPackageInfo());

            Assert.IsFalse(handling.IsCompleted);
            handled.SetResult();
            await handling;
        }

        [TestMethod]
        public async Task APacketAfterTheClientWasDisconnectedIsDropped()
        {
            var called = false;
            IChannel? channel = null;
            var client = new Mock<INetworkClient>();
            client.Setup(c => c.RegisterChannel(It.IsAny<IChannel>())).Callback((IChannel registered) => channel = registered);
            var factory = new PipelineFactory(new Mock<IDecoder>().Object, new Mock<ISessionRefHolder>().Object, [],
                new Mock<IPipelineConfiguration>().Object, () => client.Object, (_, _) =>
                {
                    called = true;
                    return Task.CompletedTask;
                });
            var session = new Mock<IAppSession>();
            session.SetupGet(s => s.SessionID).Returns("session");
            factory.OnSessionConnected(session.Object);
            Assert.IsNotNull(channel);

            await channel.DisconnectAsync();
            await factory.HandlePackageAsync(session.Object, new NosPackageInfo());

            Assert.IsFalse(called);
        }

        [TestMethod]
        public async Task APacketFromAnUnknownSessionIsDropped()
        {
            var called = false;
            var (factory, _) = Connect((_, _) =>
            {
                called = true;
                return Task.CompletedTask;
            });
            var stranger = new Mock<IAppSession>();
            stranger.SetupGet(s => s.SessionID).Returns("stranger");

            await factory.HandlePackageAsync(stranger.Object, new NosPackageInfo());

            Assert.IsFalse(called);
        }

        [TestMethod]
        [DataRow(true, LogLevel.Debug)]
        [DataRow(false, LogLevel.Warning)]
        public async Task APacketFromAClosedSessionIsDroppedQuietly(bool closed, LogLevel expected)
        {
            var logger = new Mock<ILogger<PipelineFactory>>();
            var logLanguage = new Mock<ILogLanguageLocalizer<LogLanguageKey>>();
            logLanguage.Setup(l => l[It.IsAny<LogLanguageKey>()]).Returns((LogLanguageKey key) => new LocalizedString(key.ToString(), key.ToString()));
            var factory = new PipelineFactory(new Mock<IDecoder>().Object, new Mock<ISessionRefHolder>().Object, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object,
                (_, _) => Task.CompletedTask, null, logger.Object, logLanguage.Object);
            var session = new Mock<IAppSession>();
            session.SetupGet(s => s.SessionID).Returns("gone");
            session.SetupGet(s => s.State).Returns(closed ? SessionState.Closed : SessionState.Connected);

            await factory.HandlePackageAsync(session.Object, new NosPackageInfo());

            logger.Verify(l => l.Log(expected, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [TestMethod]
        public void AClosedConnectionForgetsItsSession()
        {
            var sessions = new SessionRefHolder();
            INetworkClient? disconnected = null;
            var factory = new PipelineFactory(new Mock<IDecoder>().Object, sessions, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object,
                (_, _) => Task.CompletedTask, client => disconnected = client);
            var session = new Mock<IAppSession>();
            session.SetupGet(s => s.SessionID).Returns("session");
            factory.OnSessionConnected(session.Object);
            sessions["session"] = new RegionTypeMapping(70, NosCore.Shared.Enumerations.RegionType.EN);
            sessions["other"] = new RegionTypeMapping(71, NosCore.Shared.Enumerations.RegionType.EN);

            factory.OnSessionClosed(session.Object);

            Assert.IsNotNull(disconnected);
            Assert.IsFalse(sessions.ContainsKey("session"));
            Assert.IsTrue(sessions.ContainsKey("other"));
        }

        [TestMethod]
        public void TheDisconnectHandlerStillSeesTheSession()
        {
            var sessions = new SessionRefHolder();
            int? seen = null;
            var factory = new PipelineFactory(new Mock<IDecoder>().Object, sessions, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object,
                (_, _) => Task.CompletedTask, _ => seen = sessions["session"].SessionId);
            var session = new Mock<IAppSession>();
            session.SetupGet(s => s.SessionID).Returns("session");
            factory.OnSessionConnected(session.Object);
            sessions["session"] = new RegionTypeMapping(70, NosCore.Shared.Enumerations.RegionType.EN);

            factory.OnSessionClosed(session.Object);

            Assert.AreEqual(70, seen);
        }

        [TestMethod]
        public void AFailingDisconnectHandlerStillForgetsTheSession()
        {
            var sessions = new SessionRefHolder();
            var factory = new PipelineFactory(new Mock<IDecoder>().Object, sessions, [],
                new Mock<IPipelineConfiguration>().Object, () => new Mock<INetworkClient>().Object,
                (_, _) => Task.CompletedTask, _ => throw new InvalidOperationException());
            var session = new Mock<IAppSession>();
            session.SetupGet(s => s.SessionID).Returns("session");
            factory.OnSessionConnected(session.Object);
            sessions["session"] = new RegionTypeMapping(70, NosCore.Shared.Enumerations.RegionType.EN);

            Assert.ThrowsExactly<InvalidOperationException>(() => factory.OnSessionClosed(session.Object));

            Assert.IsFalse(sessions.ContainsKey("session"));
        }

        [TestMethod]
        public void AConnectionTheClientClosedLeavesTheRegistry()
        {
            var key = Guid.NewGuid().ToString();
            var client = new Mock<INetworkClient>();
            client.SetupGet(c => c.SessionKey).Returns(key);
            client.Setup(c => c.RegisterChannel(It.IsAny<IChannel>())).Callback(() => NetworkClientRegistry.Register(client.Object));
            var factory = new PipelineFactory(new Mock<IDecoder>().Object, new SessionRefHolder(), [],
                new Mock<IPipelineConfiguration>().Object, () => client.Object, (_, _) => Task.CompletedTask);
            var session = new Mock<IAppSession>();
            session.SetupGet(s => s.SessionID).Returns(key);
            factory.OnSessionConnected(session.Object);

            factory.OnSessionClosed(session.Object);

            Assert.IsFalse(NetworkClientRegistry.TryGetClient(key, out _));
        }
    }
}
