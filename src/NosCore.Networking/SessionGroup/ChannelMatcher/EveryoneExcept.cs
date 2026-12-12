//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System.Collections.Generic;

namespace NosCore.Networking.SessionGroup.ChannelMatcher
{
    /// <summary>
    /// A session matcher that matches every session except those in a set.
    /// </summary>
    /// <param name="excludedIds">The session identifiers to exclude from matching.</param>
    public sealed class EveryoneExcept(IReadOnlySet<string> excludedIds) : ISessionMatcher
    {
        /// <summary>
        /// Determines whether the specified session matches (is not one of the excluded sessions).
        /// </summary>
        /// <param name="sessionId">The session to test.</param>
        /// <returns>True if the session is not excluded; otherwise, false.</returns>
        public bool Matches(string sessionId) => !excludedIds.Contains(sessionId);
    }
}
