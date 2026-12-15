using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Compatibility for saved custom carousels only. Retired community ratings
// must not affect membership or order. Reads never write profile storage.
internal static class CustomCarouselCompatibility
{
    internal static JsonElement[]? Normalize(JsonElement[]? definitions)
    {
        if (definitions is null || definitions.Length > 100) return definitions;
        JsonElement[]? updated = null;
        for (var i = 0; i < definitions.Length; i++)
        {
            var definition = definitions[i];
            if (definition.ValueKind != JsonValueKind.Object) continue;
            var oldSort = definition.TryGetProperty("sort", out var sort) &&
                sort.ValueKind == JsonValueKind.String && sort.GetString() == "community";
            var oldRange = definition.TryGetProperty("ranges", out var ranges) &&
                ranges.ValueKind == JsonValueKind.Object && ranges.TryGetProperty("community_rating", out _);
            if ((!oldSort && !oldRange) || definition.GetRawText().Length > 12000) continue;

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var property in definition.EnumerateObject())
                {
                    if (oldSort && property.NameEquals("sort"))
                        writer.WriteString("sort", "latest");
                    else if (oldRange && property.NameEquals("ranges") && property.Value.ValueKind == JsonValueKind.Object)
                    {
                        writer.WriteStartObject("ranges");
                        foreach (var range in property.Value.EnumerateObject())
                            if (!range.NameEquals("community_rating")) range.WriteTo(writer);
                        writer.WriteEndObject();
                    }
                    else property.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            using var document = JsonDocument.Parse(stream.ToArray());
            updated ??= (JsonElement[])definitions.Clone();
            updated[i] = document.RootElement.Clone();
        }
        return updated ?? definitions;
    }
}
