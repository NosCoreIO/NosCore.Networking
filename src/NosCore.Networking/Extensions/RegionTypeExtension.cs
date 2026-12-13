//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System.Text;
using NosCore.Shared.Enumerations;

namespace NosCore.Networking.Extensions
{
    /// <summary>
    /// Provides extension methods for <see cref="RegionType"/>.
    /// </summary>
    public static class RegionTypeExtension
    {
        /// <summary>
        /// Gets the text encoding associated with a specific region type.
        /// </summary>
        /// <param name="region">The region type.</param>
        /// <returns>The encoding for the specified region, or the default encoding if the region is not recognized.</returns>
        public static System.Text.Encoding GetEncoding(this RegionType region)
        {
            return region switch
            {
                RegionType.ES => CodePage(1252),
                RegionType.EN => CodePage(1252),
                RegionType.FR => CodePage(1252),
                RegionType.DE => CodePage(1250),
                RegionType.IT => CodePage(1250),
                RegionType.PL => CodePage(1250),
                RegionType.CS => CodePage(1250),
                RegionType.TR => CodePage(1254),
                RegionType.RU => CodePage(1251),
                _ => System.Text.Encoding.Default
            };
        }

        // The code pages provider is registered here, so a page it lists always resolves.
        private static System.Text.Encoding CodePage(int page) =>
            CodePagesEncodingProvider.Instance.GetEncoding(page) ?? System.Text.Encoding.Default;
    }
}