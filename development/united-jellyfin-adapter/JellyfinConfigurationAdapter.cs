using System.Text.Json;
using Jellyfin.Plugin.MisioFlix.Configuration;

namespace MisioFlix.United.Development;

// Compile against the unchanged production configuration type. Do not serialize
// PluginConfiguration itself: it contains MAL OAuth settings and unrelated UI data.
internal sealed class JellyfinConfigurationAdapter(ConfigurationObservation observation)
{
    internal IngressResult Observe(PluginConfiguration c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return observation.Observe(c.UnitedCatalogSourceBytes());
    }
}
