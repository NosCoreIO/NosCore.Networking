//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Moq;
using NosCore.Networking.Resource;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Tests
{
    internal sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    internal static class LogLanguageTemplates
    {
        public static ILogLanguageLocalizer<LogLanguageKey> Create()
        {
            var localizer = new Mock<ILogLanguageLocalizer<LogLanguageKey>>();
            localizer.Setup(l => l[It.IsAny<LogLanguageKey>()]).Returns((LogLanguageKey key) =>
                new(key.ToString(), LocalizedResources.ResourceManager.GetString(key.ToString(), CultureInfo.InvariantCulture) ?? key.ToString()));
            return localizer.Object;
        }
    }
}
