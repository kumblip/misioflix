using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Only for an application/json UTF-8 response, never HTML or inline script.
// The inner canonical JSON strings must remain byte-identical after parsing.
// Avoid the default encoder's redundant escaping in the outer JSON envelope.
internal static class UnitedWireEncoding
{
    internal static JsonSerializerOptions Create() => new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };
}
