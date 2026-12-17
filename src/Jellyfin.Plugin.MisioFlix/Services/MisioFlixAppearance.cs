using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Profile identity comes only from HomePreferencesAsync's authenticated caller.
    // Sparse values preserve built-in defaults across upgrades. No CSS strings accepted.
    private static JsonElement ValidateAppearance(JsonElement? input)
    {
        if (input is not JsonElement root || root.ValueKind != JsonValueKind.Object || root.GetRawText().Length > 110000)
            throw new ArgumentException("Nieprawidłowa personalizacja");
        string[] views = ["phonePortrait", "phoneLandscape", "tablet", "desktop"];
        string[] categories = ["libraryRail", "libraryPopup", "proposalRail", "proposalPopup", "library", "searchPopup"];
        string[] marks = ["kind", "year", "seasons", "episodes", "personal", "malRating", "rounds", "rewatches", "collection", "audio", "subtitles", "flagPl", "flagOther", "genres", "play", "info", "title", "description", "arrows", "sort", "scrollbar"];
        string[] scales = ["sizecounts", "sizenavigation", "tile", "gap", "rowGap", "padding", "radius", "heading", "outer", "shelfGap", "popupWidth", "popupRadius", "frame", "malFrame", "malOffset", "popupOpacity"];
        string[] frameColorKeys = ["unwatched", "started", "watched", "waitingFirst", "waitingSecond",
            "rewatchingFirst", "rewatchingSecond", "holdFirst", "holdSecond", "droppedFirst",
            "droppedSecond", "malMixedFirst", "malMixedSecond", "pending"];
        bool IsFrameColors(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in value.EnumerateObject())
            {
                if (!frameColorKeys.Contains(field.Name, StringComparer.Ordinal) || !seen.Add(field.Name) ||
                    field.Value.ValueKind != JsonValueKind.String) return false;
                var color = field.Value.GetString();
                if (color is null || color.Length != 7 || color[0] != '#' ||
                    !color.Skip(1).All(ch => char.IsAsciiHexDigit(ch))) return false;
            }
            return true;
        }
        bool IsConfig(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object) return false;
            foreach (var field in value.EnumerateObject())
            {
                var k = field.Name; var v = field.Value;
                if (k == "roundMode") { if (v.ValueKind != JsonValueKind.String || v.GetString() is not ("full" or "rewatch" or "off")) return false; continue; }
                if (k == "orientation") { if (v.ValueKind != JsonValueKind.String || v.GetString() is not ("vertical" or "horizontal")) return false; continue; }
                if (k.StartsWith("show", StringComparison.Ordinal) && marks.Contains(k[4..], StringComparer.Ordinal)) { if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false; continue; }
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n)) return false;
                if (k is "titleLines" or "descriptionLines" or "genreCount") { if (n < 0 || n > 64) return false; continue; }
                if (!scales.Contains(k, StringComparer.Ordinal) && !(k.StartsWith("size", StringComparison.Ordinal) && marks.Contains(k[4..], StringComparer.Ordinal))) return false;
                if (n < (k is "radius" or "popupRadius" or "malOffset" ? 0 : 50) || n > 200) return false;
            }
            return true;
        }
        if (!root.TryGetProperty("templates", out var templates) || templates.ValueKind != JsonValueKind.Array || templates.GetArrayLength() > 20 ||
            !root.TryGetProperty("active", out var active) || active.ValueKind != JsonValueKind.Object) throw new ArgumentException("Nieprawidłowe szablony");
        var ids = new HashSet<string>(StringComparer.Ordinal) { "default" };
        foreach (var template in templates.EnumerateArray())
        {
            if (template.ValueKind != JsonValueKind.Object || !template.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || !Guid.TryParseExact(id.GetString(), "N", out _) || !ids.Add(id.GetString()!) ||
                !template.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()) || name.GetString()!.Length > 80 ||
                !template.TryGetProperty("views", out var settings) || settings.ValueKind != JsonValueKind.Object) throw new ArgumentException("Nieprawidłowy szablon");
            if (template.TryGetProperty("frameColors", out var colors) && !IsFrameColors(colors))
                throw new ArgumentException("Nieprawidłowe kolory ramek");
            foreach (var view in settings.EnumerateObject())
            {
                if (!views.Contains(view.Name, StringComparer.Ordinal) || view.Value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Nieprawidłowy widok");
                foreach (var category in view.Value.EnumerateObject())
                {
                    if (category.Name == "homeSwitches")
                    {
                        if (view.Name is not ("phonePortrait" or "phoneLandscape") || category.Value.ValueKind != JsonValueKind.Object ||
                            category.Value.EnumerateObject().Any(field => field.Name is not ("wrap" or "hideTrack") || field.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
                            throw new ArgumentException("Nieprawidłowe ustawienia przełączników strony głównej");
                        continue;
                    }
                    if (!categories.Contains(category.Name, StringComparer.Ordinal) || !IsConfig(category.Value)) throw new ArgumentException("Nieprawidłowe ustawienia wyglądu");
                }
            }
        }
        foreach (var view in active.EnumerateObject())
            if (!views.Contains(view.Name, StringComparer.Ordinal) || view.Value.ValueKind != JsonValueKind.String || !ids.Contains(view.Value.GetString()!)) throw new ArgumentException("Nieprawidłowy aktywny szablon");
        return root.Clone();
    }
}

