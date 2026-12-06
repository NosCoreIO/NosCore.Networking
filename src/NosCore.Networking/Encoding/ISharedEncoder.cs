//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

namespace NosCore.Networking.Encoding
{
    /// <summary>
    /// An encoder whose output depends only on the packets and on an encoding shared by many
    /// clients, so a broadcast can encode once per encoding instead of once per client.
    /// </summary>
    public interface ISharedEncoder : IEncoder
    {
        /// <summary>
        /// Gets the encoding the encoder uses for a client; clients with equal encodings get the same bytes.
        /// </summary>
        /// <param name="clientSessionId">The client session identifier.</param>
        /// <returns>A value that is equal for every client encoded the same way.</returns>
        object EncodingOf(string clientSessionId);
    }
}
