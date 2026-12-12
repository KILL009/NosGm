// Only the unused Language singleton's configuration dependency is shimmed.
// The ClientRegionMap class itself is compiled unchanged from production.
// No server configuration is loaded and Language.Instance is never accessed.
namespace NosGm.Configuration
{
    internal static class ServerConfiguration
    {
        internal const string Language = "en";
    }
}
