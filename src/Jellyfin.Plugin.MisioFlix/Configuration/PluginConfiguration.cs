using MediaBrowser.Model.Plugins;
using System.Collections.Generic;

namespace Jellyfin.Plugin.MisioFlix.Configuration;

/// <summary>MisioFlix never writes to media files or NFO.</summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool Enabled { get; set; } = true;
    // Web compatibility switches; old configurations keep the original behavior.
    public bool WebSkinEnabled { get; set; } = true;
    public bool WebHomeEnabled { get; set; } = true;
    public bool WebDetailsEnabled { get; set; } = true;
    public bool WebLibraryScrollEnabled { get; set; } = true;
    public bool WebNextWatchEnabled { get; set; } = true;
    public bool WebPlayerBackEnabled { get; set; } = true;
    public bool WebMalEnabled { get; set; } = true;
    public bool WebLanguageFlagsEnabled { get; set; } = true;
    public bool WebLocalWatchEnabled { get; set; } = true;
    public bool WebDiagnosticsEnabled { get; set; } = true;
    public bool AutoRefreshLanguageFlags { get; set; } = true;
    // Only CHECK for updates every 15 minutes. Installation always requires admin action.
    public bool AutoCheckUpdates { get; set; } = true;
    // Synchronize native Jellyfin BoxSets bidirectionally from <set> tags; prune only tracked links.
    public bool AutoSyncNfoCollections { get; set; } = true;
    // Admin-selected home recommendation rows. Empty list means no rows.
    // Only genre names: never tokens, private per-user watch state or credentials.
    public List<string> RecommendationGenres { get; set; } = new();
    // v0.4.108: independent admin-created recommendation rows (AND / OR).
    // Legacy RecommendationGenres is retained only for old installation migrations.
    public List<MisioFlixRecommendationSet> RecommendationSets { get; set; } = new();
    // Register this callback URL in the MAL API application. Never commit credentials.
    public string MalClientId { get; set; } = string.Empty;
    public string MalClientSecret { get; set; } = string.Empty;
    public string MalRedirectUri { get; set; } = string.Empty;


    // Path seen FROM INSIDE the Jellyfin container, NOT the NAS host path.
    public string AnimeRoot { get; set; } = "/media/raid/animelektor";
    // Future second anime library: original sound + English subtitles, folder named "anime".
    // Not an AnimeEN directory; keep AnimeRoot unchanged for all existing installations.
    public string AnimeOriginalRoot { get; set; } = "/media/raid/anime";


    // Administration panel: real Jellyfin libraries, keyed by stable ItemId.
    // Empty/unconfigured retains legacy anime roots; never writes media files.
    public bool LibraryPathsConfigured { get; set; } = false;
    // Cache revision changes when paths/roles change, not on every media request.
    public string LibraryPathsRevision { get; set; } = string.Empty;
    public List<MisioFlixLibraryPath> LibraryPaths { get; set; } = new();

    // Home carousel order is independent of Jellyfin's library order and folder names.
    // IDs are Jellyfin library GUIDs, plus the virtual ID "collections".
    // Absent/new libraries are appended automatically; no folder paths are trusted here.
    public List<string> HomeCarouselOrder { get; set; } = new();
    public List<string> HiddenHomeCarousels { get; set; } = new();

    // Only local loopback is allowed by CatalogService. Keep the server port here.
    public string JellyfinLoopbackUrl { get; set; } = "http://127.0.0.1:8096";

    // One allowlist for the experimental producer and configuration observer.
    // Never serialize the OAuth settings into the source fingerprint.
    internal byte[] UnitedCatalogSourceBytes()=>System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
    {
        Enabled,WebMalEnabled,WebLanguageFlagsEnabled,WebLocalWatchEnabled,
        LibraryPathsConfigured,LibraryPathsRevision,LibraryPaths,AnimeRoot,AnimeOriginalRoot,JellyfinLoopbackUrl,
        RecommendationSets,RecommendationGenres,HomeCarouselOrder,HiddenHomeCarousels,
        AutoSyncNfoCollections,AutoRefreshLanguageFlags
    });
}


/// <summary>One admin-defined genre recommendation rail; no user-private data.</summary>
public sealed class MisioFlixRecommendationSet
{
    public List<string> Genres { get; set; } = new();
    public bool MatchAll { get; set; } = false;
    // Empty LibraryIds together with AllLibraries=true means EVERY current and future library.
    // Older saved presets deserialize as AllLibraries=true: no migration or accidental filtering.
    public bool AllLibraries { get; set; } = true;
    public List<string> LibraryIds { get; set; } = new();
    // Opt-out selection: a new Jellyfin library is included automatically.
    // Persist ONLY manually excluded stable library IDs per proposal.
    public List<string> ExcludedLibraryIds { get; set; } = new();
}


/// <summary>Library-specific root selection saved from the administrator's Jellyfin libraries.</summary>
public sealed class MisioFlixLibraryPath
{
    public string LibraryId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    // other, anime_pl, anime_eng, anime_both.
    // The administrator classifies whole libraries, never individual media by tag.
    public string Role { get; set; } = "other";
    // pl, en, auto. Optional audio fallback ONLY for single, unlabeled tracks.
    public string AudioLanguage { get; set; } = "auto";
    public List<string> Paths { get; set; } = new();
    // Jellyfin's last observed roots: distinguishes custom override from following a rename.
    public List<string> JellyfinPaths { get; set; } = new();
}
