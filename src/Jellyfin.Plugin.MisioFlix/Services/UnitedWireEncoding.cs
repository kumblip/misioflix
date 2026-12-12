using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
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

    // Explicit gzip refusal overrides a wildcard. Malformed or ambiguous
    // values fall back to identity. Never interpret a substring as a coding.
    internal static bool AcceptsGzip(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        double? gzip = null, wildcard = null;
        foreach (var part in value.Split(','))
        {
            if (!StringWithQualityHeaderValue.TryParse(part.Trim(), out var encoding) || encoding is null)
                return false;
            if (string.Equals(encoding.Value, "gzip", StringComparison.OrdinalIgnoreCase))
            {
                if (gzip.HasValue) return false;
                gzip = encoding.Quality ?? 1;
            }
            else if (encoding.Value == "*")
            {
                if (wildcard.HasValue) return false;
                wildcard = encoding.Quality ?? 1;
            }
        }
        return (gzip ?? wildcard ?? 0) > 0;
    }

    // Stream directly to the response: no second complete JSON byte array.
    // Fastest is deliberately chosen to limit server CPU and time to first byte.
    internal static async Task WriteGzipAsync<T>(Stream output, T value, JsonSerializerOptions options, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        await using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
        await JsonSerializer.SerializeAsync(gzip, value, options, cancel).ConfigureAwait(false);
    }
}
