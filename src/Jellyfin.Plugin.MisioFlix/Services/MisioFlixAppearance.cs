using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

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
        string[] categories = ["libraryRail", "libraryPopup", "proposalRail", "proposalPopup", "library"];
        string[] marks = ["kind", "year", "seasons", "episodes", "personal", "malRating", "rounds", "rewatches", "collection", "audio", "subtitles", "flagPl", "flagOther", "genres", "play", "info", "title", "description", "arrows", "sort", "scrollbar"];
        string[] scales = ["sizecounts", "sizenavigation", "tile", "gap", "rowGap", "padding", "radius", "heading", "outer", "shelfGap", "popupWidth", "popupRadius", "frame", "malFrame", "malOffset", "popupOpacity"];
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
            foreach (var view in settings.EnumerateObject())
            {
                if (!views.Contains(view.Name, StringComparer.Ordinal) || view.Value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Nieprawidłowy widok");
                foreach (var category in view.Value.EnumerateObject())
                    if (!categories.Contains(category.Name, StringComparer.Ordinal) || !IsConfig(category.Value)) throw new ArgumentException("Nieprawidłowe ustawienia wyglądu");
            }
        }
        foreach (var view in active.EnumerateObject())
            if (!views.Contains(view.Name, StringComparer.Ordinal) || view.Value.ValueKind != JsonValueKind.String || !ids.Contains(view.Value.GetString()!)) throw new ArgumentException("Nieprawidłowy aktywny szablon");
        return root.Clone();
    }
    // A device capability is generated in the browser, independent of the Jellyfin
    // profile. The server stores only its SHA-256 digest, never the capability.
    public sealed record DeviceAppearanceEdit(
        [property: System.Text.Json.Serialization.JsonPropertyName("appearance")] JsonElement? Appearance = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("publish")] JsonElement? Publish = null);
    private static JsonElement DefaultDeviceAppearance() => JsonSerializer.SerializeToElement(new
    {
        templates=Array.Empty<object>(), active=new { phonePortrait="default", phoneLandscape="default", tablet="default", desktop="default" }
    });
    public async Task<object> DeviceAppearanceAsync(HttpRequest caller, DeviceAppearanceEdit? edit, CancellationToken cancel)
    {
        var user=Guid.Parse(await GetAuthenticatedUserIdAsync(caller,cancel).ConfigureAwait(false));
        var device=caller.Headers["X-MisioFlix-Device"].ToString();
        if(device.Length!=64||device.Any(c=>!Uri.IsHexDigit(c)))throw new ArgumentException("Nieprawidłowy identyfikator urządzenia");
        var owner=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.ToLowerInvariant())));
        await HomePreferencesGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var db=PreferencesDb;
            db.ImportSource("device-appearance",()=>Array.Empty<UnitedCatalogStore.SourceRow>());
            db.ImportSource("portable-appearance",()=>Array.Empty<UnitedCatalogStore.SourceRow>());
            var profiles=await ReadHomePreferencesFileAsync(cancel).ConfigureAwait(false);
            var legacy=profiles.GetValueOrDefault(user)?.Appearance;
            var stored=db.ReadSourceRecord("device-appearance",owner,"state");
            // Legacy profile settings are only an initial seed. The first visit
            // on this browser creates a device record; changing profile never replaces it.
            var appearance=stored is null?(legacy.HasValue?ValidateAppearance(legacy):DefaultDeviceAppearance()):ValidateAppearance(UnitedCatalogStore.ReadSourceValue<JsonElement>(stored));
            var portable=db.ReadSourceRecord("portable-appearance",user.ToString("N"),"templates");
            var library=portable is null?(legacy.HasValue?ValidateAppearance(legacy):DefaultDeviceAppearance()):ValidateAppearance(UnitedCatalogStore.ReadSourceValue<JsonElement>(portable));
            if(edit is not null)
            {
                if(edit.Appearance.HasValue==edit.Publish.HasValue)throw new ArgumentException("Wybierz zapis urządzenia albo szablonu");
                if(edit.Appearance.HasValue)appearance=ValidateAppearance(edit.Appearance);
                else
                {
                    var proposed=ValidateAppearance(JsonSerializer.SerializeToElement(new { templates=new[]{edit.Publish!.Value},active=new Dictionary<string,string>() }));
                    var template=proposed.GetProperty("templates")[0];var id=template.GetProperty("id").GetString();
                    var templates=library.GetProperty("templates").EnumerateArray().Where(t=>t.GetProperty("id").GetString()!=id).Append(template).ToArray();
                    library=ValidateAppearance(JsonSerializer.SerializeToElement(new { templates,active=new Dictionary<string,string>() }));
                    db.WriteSource("portable-appearance",new[]{UnitedCatalogStore.Source(user,"templates",library)});
                }
            }
            if(stored is null||edit?.Appearance.HasValue==true)
                db.WriteSource("device-appearance",new[]{new UnitedCatalogStore.SourceRow(owner,"state",appearance.GetRawText())});
            return new { appearance,templates=library.GetProperty("templates") };
        }
        finally{HomePreferencesGate.Release();}
    }
}
