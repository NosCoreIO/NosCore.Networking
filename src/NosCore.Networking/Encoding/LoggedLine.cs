//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using System;
using System.Linq;

namespace NosCore.Networking.Encoding
{
    /// <summary>
    /// What a received line may show in a log.
    /// </summary>
    internal static class LoggedLine
    {
        /// <summary>
        /// Cuts a line that carries a password or a sign-in token after its header, and leaves any other as it is.
        /// </summary>
        /// <param name="line">The decrypted line, with or without its keep-alive number.</param>
        /// <returns>The text to log.</returns>
        public static string WithoutSecrets(string? line)
        {
            var words = (line ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var header = words.FirstOrDefault(word => !ushort.TryParse(word, out _));
            var isSecret = header != null && (header.StartsWith("NoS", StringComparison.OrdinalIgnoreCase)
                || header.Equals("Char_DEL", StringComparison.OrdinalIgnoreCase));
            return isSecret ? $"{header} ***" : line ?? string.Empty;
        }
    }
}
