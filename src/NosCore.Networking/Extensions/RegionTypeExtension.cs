//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using NosCore.Shared.Enumerations;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Extensions
{
    /// <summary>
    /// Kept for existing callers; the code page table now lives in NosCore.Shared.
    /// </summary>
    public static class RegionTypeExtension
    {
        /// <summary>
        /// Gets the code page the client of <paramref name="region"/> uses for text.
        /// </summary>
        [Obsolete("Use NosCore.Shared.I18N.RegionTypeEncoding.GetEncoding.")]
        public static System.Text.Encoding GetEncoding(this RegionType region) => RegionTypeEncoding.GetEncoding(region);
    }
}
