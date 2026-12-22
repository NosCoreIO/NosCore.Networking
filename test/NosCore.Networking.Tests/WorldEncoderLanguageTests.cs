//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using Microsoft.VisualStudio.TestTools.UnitTesting;
using NosCore.Shared.Enumerations;
using NosCore.Shared.I18N;

namespace NosCore.Networking.Tests
{
    [TestClass]
    public class WorldEncoderLanguageTests
    {
        // Italian client text decodes as Western: è à ò, not č ŕ ň.
        [TestMethod]
        public void ItalianLettersKeepTheirWesternBytes()
        {
            CollectionAssert.AreEqual(new byte[] { 0xE8, 0xE0, 0xF2 }, RegionType.IT.GetEncoding().GetBytes("èàò"));
        }
    }
}
