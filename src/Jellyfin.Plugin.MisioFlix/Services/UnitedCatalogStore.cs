using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.MisioFlix.Services;

// No auth tokens or filesystem paths are permitted in the projection. The
// caller MUST derive this scope from the current authenticated Jellyfin user.
public sealed record UnitedCatalogScope(Guid Server, Guid Profile)
{
    public string Key => $"{Server:N}:{Profile:N}";
}

/// <summary>One complete authorized generation, produced by the source adapter.
/// A row uses the canonical CatalogItem field names and additional card/personal
/// fields. Library-specific display overrides belong inside that same row.
/// Never construct a projection from unverified old cache or client-supplied IDs.
/// </summary>
public interface IUnitedCatalogProof { long EstimatedBytes { get; } }
public sealed record UnitedCatalogProjection(UnitedCatalogScope Scope, JsonElement Header, IReadOnlyList<JsonElement> Rows, IUnitedCatalogProof? Proof = null)
{
    // Server-only comparison inputs; never a persisted access grant or wire field.
    internal string? ColdEvidence {get;init;}
#if UNITED_ENGINE_DEVELOPMENT
    internal global::MisioFlix.United.Development.ProducerSourceObservation? ObservedSources {get;init;}
#endif
}
public sealed record UnitedLanguageFields(bool? PolishAudio,bool? PolishSubtitles,bool? EnglishSubtitles,bool? OtherAudio,bool? OtherSubtitles,JsonElement? Flags);
public sealed record UnitedWatchlistPatch(UnitedCatalogScope Scope,IReadOnlyDictionary<Guid,DateTimeOffset?> Changes,IUnitedCatalogProof Proof,IReadOnlyDictionary<Guid,double?>? NativeRatings=null,
    IReadOnlyDictionary<Guid,JsonElement>? PersonalRows=null,JsonElement? Resume=null,JsonElement? PendingMal=null,IReadOnlyDictionary<Guid,UnitedLanguageFields>? LanguageRows=null,string? LanguageRevision=null,JsonElement? MalHeader=null,bool RefreshMetadata=false)
{
    internal string? ColdEvidence {get;init;}
}
public sealed record UnitedPatchBaseline(IReadOnlyDictionary<string,UnitedCatalogEntry> Entries,string HeaderJson);

public sealed record UnitedCatalogEntry(string Id, string Hash, string Json);
public sealed record UnitedHeaderEdit(string[] Path,string? Json);
public sealed record UnitedCarouselView(string Key,string MembersJson);
public sealed record UnitedCatalogPacket(int SchemaVersion, string Mode, string? BaseRevision,
    string Revision, string HeaderJson, int Count, UnitedCatalogEntry[] Changed, string[] Removed)
{
    // The United wire protocol is independent of Jellyfin's MVC JSON defaults.
    // Explicit nulls are significant (full baseRevision and header removals).
    internal static readonly JsonSerializerOptions WireJson = UnitedWireEncoding.Create();
    public string? SourceRevision {get;init;}
    public string? AccessRevision {get;init;}
    public bool DiskPersisted {get;init;}
    public bool ReconciliationPending {get;init;}
    public UnitedHeaderEdit[]? HeaderEdits {get;init;}
    public UnitedCarouselView[]? CarouselViews {get;init;}
    public string[]? RemovedCarouselViews {get;init;}
}

/// <summary>Revision protocol and bounded, atomic derived snapshot storage.
/// This does not grant authorization. Every exchange obtains a current,
/// complete authorized generation from the supplied source adapter.</summary>
public sealed partial class UnitedCatalogStore
{
    public const int Schema = 1;
    public const int MaxRows = 60_000;
    public const long MaxSnapshotBytes = 128L * 1024 * 1024;
    internal const int MaxHeaderBytes = 4 * 1024 * 1024;
    // Advisory threshold only: this database also holds irreplaceable user history.
    public const long DatabaseWarningBytes = 512L * 1024 * 1024;
    private static readonly SemaphoreSlim[] ScopeGates = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1,1)).ToArray();
    private static readonly SemaphoreSlim DiskGate = new(1,1);
    private readonly string _directory;

    private sealed record Snapshot(string Revision, string HeaderJson, SortedDictionary<string,UnitedCatalogEntry> Entries, IUnitedCatalogProof? Proof = null,long WireBytes=0,IReadOnlyDictionary<string,string>? CarouselViews=null,string? ColdEvidence=null);

    public UnitedCatalogStore(string directory) => _directory = Path.GetFullPath(directory);

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static bool GuidN(string? id) => id is { Length:32 } && Guid.TryParseExact(id,"N",out var guid) && guid != Guid.Empty && guid.ToString("N") == id;
    private static bool Hash(string? value) => value is { Length:64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static void Require(bool ok, string error) { if (!ok) throw new InvalidDataException(error); }
    private static string? Field(JsonElement element,string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name,out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static JsonElement[] ArrayField(JsonElement element,string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name,out var value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Invalid United array: {name}");
        return value.EnumerateArray().ToArray();
    }
    private static string[] StringArray(JsonElement row,string name)
    {
        var values=ArrayField(row,name);
        Require(values.All(x=>x.ValueKind==JsonValueKind.String),$"Invalid United strings: {name}");
        return values.Select(x=>x.GetString()!).ToArray();
    }
    private static string Canonical(JsonElement element)
    {
        using var buffer = new MemoryStream();
        using(var writer = new Utf8JsonWriter(buffer,new JsonWriterOptions { MaxDepth=48 })) Write(element,writer);
        return Encoding.UTF8.GetString(buffer.ToArray());
        static void Write(JsonElement e, Utf8JsonWriter w)
        {
            switch(e.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteStartObject();
                    var keys=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var p in e.EnumerateObject().OrderBy(x=>x.Name,StringComparer.Ordinal))
                    {
                        Require(keys.Add(p.Name),"Duplicate United field");
                        // Deliberately refuse credential/path fields even in nested objects.
                        Require(p.Name.ToLowerInvariant() is not ("token" or "accesstoken" or "access_token" or "authorization" or "refreshtoken" or "refresh_token" or "path" or "mediapath" or "password" or "secret"),"Private credential/path in United projection");
                        w.WritePropertyName(p.Name);Write(p.Value,w);
                    }
                    w.WriteEndObject();break;
                case JsonValueKind.Array:
                    w.WriteStartArray();foreach(var v in e.EnumerateArray())Write(v,w);w.WriteEndArray();break;
                default:e.WriteTo(w);break;
            }
        }
    }
    private static Snapshot Build(UnitedCatalogScope expected,UnitedCatalogProjection projection,CancellationToken cancel,Snapshot? previous=null,bool materialize=true,IReadOnlyDictionary<string,string>? storedViews=null)
    {
        Require(expected.Server!=Guid.Empty&&expected.Profile!=Guid.Empty&&projection.Scope==expected,"United authenticated scope mismatch");
        Require(projection.Rows.Count<=MaxRows,"United row limit exceeded");
        var header=projection.Header;
        Require(Field(header,"server")==expected.Server.ToString("N")&&Field(header,"profile")==expected.Profile.ToString("N"),"United header scope mismatch");
        Require(header.TryGetProperty("schemaVersion",out var schema)&&schema.TryGetInt32(out var n)&&n==Schema,"United schema mismatch");
        Require(Field(header,"languageRevision") is not null,"Missing United language revision");
        Require(header.TryGetProperty("malAccount",out var mal)&&(mal.ValueKind==JsonValueKind.Null||mal.ValueKind==JsonValueKind.Number&&mal.TryGetInt64(out var account)&&account>=0&&account<=9_007_199_254_740_991L),"Invalid United MAL account");
        var coverage=StringArray(header,"coverage");Require(coverage.Distinct(StringComparer.Ordinal).Count()==coverage.Length,"Duplicate United coverage");
        var libraries=new HashSet<string>(StringComparer.Ordinal);
        foreach(var lib in ArrayField(header,"libraries"))
        {
            var id=Field(lib,"id");Require(GuidN(id)&&libraries.Add(id!)&&Field(lib,"name") is not null&&Field(lib,"category") is not null,"Invalid United library");
        }
        var entries=new SortedDictionary<string,UnitedCatalogEntry>(StringComparer.Ordinal);
        var rows=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        var headerJson=materialize?Canonical(header):header.GetRawText();long bytes=Encoding.UTF8.GetByteCount(headerJson);
        Require(bytes<=MaxHeaderBytes,"United header too large");
        foreach(var row in projection.Rows)
        {
            cancel.ThrowIfCancellationRequested();
            var id=Field(row,"id");var type=Field(row,"type");
            Require(GuidN(id)&&(type is "Movie" or "Series" or "Season" or "BoxSet"),"Invalid United item");
            Require(Field(row,"title") is not null,"Missing United title");
            var memberships=StringArray(row,"library_ids");
            Require(memberships.All(x=>libraries.Contains(x))&&memberships.Distinct(StringComparer.Ordinal).Count()==memberships.Length,"Unauthorized library reference");
            if(row.TryGetProperty("shelf_ids",out _))Require(StringArray(row,"shelf_ids").All(memberships.Contains),"Unauthorized United shelf reference");
            Require(rows.TryAdd(id!,row),"Duplicate United item");
            // The disk reader already canonicalized and verified each row hash.
            var json=materialize?Canonical(row):row.GetRawText();var length=Encoding.UTF8.GetByteCount(json);bytes+=length+256;
            Require(length<=1024*1024&&bytes<=MaxSnapshotBytes,"United snapshot size exceeded");
            entries.Add(id!,previous is not null&&previous.Entries.TryGetValue(id!,out var old)&&old.Json==json?old:new(id!,Digest(json),json));
        }
        foreach(var (id,row) in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(Field(row,"type")=="Season")
            {
                var parent=Field(row,"parent_series_id");
                Require(GuidN(parent)&&rows.TryGetValue(parent!,out var root)&&Field(root,"type")=="Series","Orphaned United season");
            }
            if(row.TryGetProperty("collection_ids",out _))
                foreach(var collection in StringArray(row,"collection_ids"))
                    Require(GuidN(collection)&&rows.TryGetValue(collection,out var box)&&Field(box,"type")=="BoxSet","Unauthorized United collection reference");
            if(row.TryGetProperty("member_ids",out _))
                foreach(var member in StringArray(row,"member_ids"))
                    Require(Field(row,"type")=="BoxSet"&&GuidN(member)&&rows.ContainsKey(member),"Unauthorized United collection member");
        }
        if(!materialize&&header.TryGetProperty("carouselIndex",out var savedIndex))
        {
            Require(savedIndex.ValueKind==JsonValueKind.Object,"Invalid United carousel index");
            var orderedIds=entries.Keys.ToArray();
            foreach(var view in savedIndex.EnumerateObject())
            {
                var ids=CarouselMembers(view.Value,orderedIds);
                Require(ids is not null&&ids.All(entries.ContainsKey)&&ids.Distinct(StringComparer.Ordinal).Count()==ids.Length,"Unauthorized United carousel member");
            }
        }
        IReadOnlyDictionary<string,string>? carouselViews=storedViews;
        if(materialize)
        {
            var indexed=MaterializeCarouselHeader(headerJson,rows,entries,cancel,previous);
            bytes+=Encoding.UTF8.GetByteCount(indexed.Header)-Encoding.UTF8.GetByteCount(headerJson);
            headerJson=indexed.Header;carouselViews=indexed.Views;
        }
        else ValidateExternalCarouselViews(header,storedViews,entries.Keys,cancel);
        bytes+=CarouselBytes(carouselViews);
        Require(Encoding.UTF8.GetByteCount(headerJson)<=MaxHeaderBytes&&bytes<=MaxSnapshotBytes,"United snapshot size exceeded (including carousel views)");
        var manifest=new StringBuilder(Digest(headerJson)).Append('\n');
        foreach(var (id,e) in entries)manifest.Append(id).Append(':').Append(e.Hash).Append('\n');
        return new Snapshot(Digest(manifest.ToString()),headerJson,entries,projection.Proof,bytes,carouselViews,projection.ColdEvidence);
    }
    internal static bool AdvanceLanguageHeader(JsonObject header,string revision)
    {
        var old=header["languageRevision"]?.GetValue<string>();
        if(string.IsNullOrEmpty(old)||string.IsNullOrEmpty(revision)||header["libraries"] is not JsonArray libraries)return false;
        var suffix=":audio:"+old;
        foreach(var value in libraries)
        {
            if(value is not JsonObject library)return false;
            if(library["catalogRevision"] is not JsonValue field||!field.TryGetValue<string>(out var existing)||existing is null)return false;
            if(!existing.EndsWith(suffix,StringComparison.Ordinal))return false;
            library["catalogRevision"]=existing[..^suffix.Length]+":audio:"+revision;
        }
        header["languageRevision"]=revision;return true;
    }
    private static Snapshot? PatchWatchlist(UnitedCatalogScope scope,Snapshot previous,UnitedWatchlistPatch patch,CancellationToken cancel)
    {
        Require(patch.Scope==scope,"United patch scope mismatch");
        if(patch.Changes.Count+(patch.NativeRatings?.Count??0)+(patch.PersonalRows?.Count??0)+(patch.LanguageRows?.Count??0)>MaxRows)return null;
        var entries=new SortedDictionary<string,UnitedCatalogEntry>(previous.Entries,StringComparer.Ordinal);
        long bytes=previous.WireBytes;
        foreach(var (guid,at) in patch.Changes)
        {
            cancel.ThrowIfCancellationRequested();var id=guid.ToString("N");
            if(!entries.TryGetValue(id,out var old))continue; // never add an inaccessible record
            var row=JsonNode.Parse(old.Json)!.AsObject();
            if(row["type"]?.GetValue<string>() is not ("Movie" or "Series"))return null;
            if(at.HasValue)row["plannedAt"]=JsonSerializer.SerializeToNode(at.Value);else row.Remove("plannedAt");
            var json=Canonical(JsonSerializer.SerializeToElement(row));var length=Encoding.UTF8.GetByteCount(json);
            bytes+=length-Encoding.UTF8.GetByteCount(old.Json);
            if(length>1024*1024||bytes>MaxSnapshotBytes)return null;
            if(json!=old.Json)entries[id]=new(id,Digest(json),json);
        }
        if(patch.NativeRatings is { } ratings)
        {
            foreach(var (guid,rating) in ratings)
            {
                cancel.ThrowIfCancellationRequested();var id=guid.ToString("N");
                if(!entries.TryGetValue(id,out var old))continue;
                if(rating.HasValue&&(!double.IsFinite(rating.Value)||rating.Value<=0||rating.Value>10))return null;
                var row=JsonNode.Parse(old.Json)!.AsObject();
                // A native rating is independent of every other field only for ordinary
                // native media. Anime/MAL, folders, seasons and collections use full projection.
                if(row["type"]?.GetValue<string>() is not ("Movie" or "Series")||row["nativeType"]?.GetValue<string>()!=row["type"]?.GetValue<string>()||row["anime"]?.GetValue<bool>()!=false)return null;
                var oldRating=row["rating"]?.GetValue<double>();if(oldRating==rating)continue;
                row["rating"]=JsonSerializer.SerializeToNode(rating);row["rating_known"]=true;
                if(row["card"] is JsonObject card)card["userRating"]=JsonSerializer.SerializeToNode(rating);else return null;
                if(row["cardVariants"] is JsonObject variants)foreach(var variant in variants)
                {
                    if(variant.Value is not JsonObject c||c["anime"]?.GetValue<bool>()!=false)return null;
                    c["userRating"]=JsonSerializer.SerializeToNode(rating);
                }
                if(row["facts"] is JsonObject facts){facts["rating"]=JsonSerializer.SerializeToNode(rating);facts["rating_known"]=true;}
                var json=Canonical(JsonSerializer.SerializeToElement(row));var length=Encoding.UTF8.GetByteCount(json);
                bytes+=length-Encoding.UTF8.GetByteCount(old.Json);
                if(length>1024*1024||bytes>MaxSnapshotBytes)return null;
                if(json!=old.Json)entries[id]=new(id,Digest(json),json);
            }
        }
        if(patch.PersonalRows is { } personalRows)
        {
            foreach(var (guid,value) in personalRows)
            {
                cancel.ThrowIfCancellationRequested();var id=guid.ToString("N");
                if(!entries.TryGetValue(id,out var old)||Field(value,"id")!=id)return null;
                var before=JsonNode.Parse(old.Json)!.AsObject();var after=JsonNode.Parse(value.GetRawText())!.AsObject();
                if(!SameUnitedStructure(before,after,patch.RefreshMetadata))return null;
                var json=Canonical(value);var length=Encoding.UTF8.GetByteCount(json);
                bytes+=length-Encoding.UTF8.GetByteCount(old.Json);
                if(length>1024*1024||bytes>MaxSnapshotBytes)return null;
                if(json!=old.Json)entries[id]=new(id,Digest(json),json);
            }
        }
        if(patch.LanguageRows is { } languageRows)
        {
            if(string.IsNullOrEmpty(patch.LanguageRevision))return null;
            foreach(var (guid,value) in languageRows)
            {
                cancel.ThrowIfCancellationRequested();var id=guid.ToString("N");
                if(!entries.TryGetValue(id,out var old))return null;
                var row=JsonNode.Parse(old.Json)!.AsObject();
                if(row["type"]?.GetValue<string>() is not ("Movie" or "Series" or "Season"))return null;
                var native=row["nativeType"]?.GetValue<string>();
                if(native=="Folder"){if(value.Flags.HasValue)return null;}
                else if(native is not ("Movie" or "Series" or "Season")||value.Flags is not JsonElement flags||Field(flags,"id")!=id)return null;
                row["pl_audio"]=JsonSerializer.SerializeToNode(value.PolishAudio);
                row["pl_subtitles"]=JsonSerializer.SerializeToNode(value.PolishSubtitles);
                row["en_subtitles"]=JsonSerializer.SerializeToNode(value.EnglishSubtitles);
                row["other_audio"]=JsonSerializer.SerializeToNode(value.OtherAudio);
                row["other_subtitles"]=JsonSerializer.SerializeToNode(value.OtherSubtitles);
                if(value.Flags is JsonElement flag)row["flags"]=JsonNode.Parse(flag.GetRawText());
                var json=Canonical(JsonSerializer.SerializeToElement(row));var length=Encoding.UTF8.GetByteCount(json);
                bytes+=length-Encoding.UTF8.GetByteCount(old.Json);
                if(length>1024*1024||bytes>MaxSnapshotBytes)return null;
                if(json!=old.Json)entries[id]=new(id,Digest(json),json);
            }
        }
        var headerJson=previous.HeaderJson;
        if(patch.Resume.HasValue||patch.PendingMal.HasValue||patch.LanguageRevision is not null||patch.MalHeader.HasValue)
        {
            var header=JsonNode.Parse(previous.HeaderJson)!.AsObject();
            if(patch.LanguageRevision is not null&&!AdvanceLanguageHeader(header,patch.LanguageRevision))return null;
            if(patch.Resume is JsonElement resume)
            {
            // Only the already-authorized roots in this snapshot can appear in the resume header.
            foreach(var entry in ArrayField(resume,"items").Concat(ArrayField(resume,"hidden")))
                if(!Guid.TryParse(Field(entry,"catalog_id"),out var root)||!entries.ContainsKey(root.ToString("N")))return null;
            header["resume"]=JsonNode.Parse(resume.GetRawText());
            }
            if(patch.PendingMal is JsonElement pending)
            {
                foreach(var entry in ArrayField(pending,"items"))
                    if(!Guid.TryParse(Field(entry,"id"),out var editor)||!entries.ContainsKey(editor.ToString("N"))||
                       !Guid.TryParse(Field(entry,"scopeId"),out var target)||!entries.ContainsKey(target.ToString("N")))return null;
                header["pendingMal"]=JsonNode.Parse(pending.GetRawText());
            }
            if(patch.MalHeader is JsonElement mal)
            {
                // Do not accept a replacement for a different account or an incomplete export.
                if(mal.ValueKind!=JsonValueKind.Object||!mal.TryGetProperty("account",out var account)||!account.TryGetInt32(out var accountId)||accountId<=0||
                    header["malAccount"]?.GetValue<int>()!=accountId||!mal.TryGetProperty("complete",out var complete)||complete.ValueKind!=JsonValueKind.True||
                    !mal.TryGetProperty("full",out var full)||full.ValueKind!=JsonValueKind.True)return null;
                header["mal"]=JsonNode.Parse(mal.GetRawText());
            }
            headerJson=Canonical(JsonSerializer.SerializeToElement(header));
            var length=Encoding.UTF8.GetByteCount(headerJson);bytes+=length-Encoding.UTF8.GetByteCount(previous.HeaderJson);
            if(length>MaxHeaderBytes||bytes>MaxSnapshotBytes)return null;
        }
        IReadOnlyDictionary<string,string>? carouselViews=previous.CarouselViews;
        using(var currentHeader=JsonDocument.Parse(headerJson))
        if(currentHeader.RootElement.TryGetProperty("carouselRules",out _))
        {
            var indexed=MaterializeCarouselHeader(headerJson,entries.ToDictionary(x=>x.Key,x=>JsonSerializer.Deserialize<JsonElement>(x.Value.Json),StringComparer.Ordinal),entries,cancel,previous);
            bytes+=Encoding.UTF8.GetByteCount(indexed.Header)-Encoding.UTF8.GetByteCount(headerJson)+CarouselBytes(indexed.Views)-CarouselBytes(previous.CarouselViews);
            if(bytes>MaxSnapshotBytes||Encoding.UTF8.GetByteCount(indexed.Header)>MaxHeaderBytes)return null;
            headerJson=indexed.Header;carouselViews=indexed.Views;
        }
        var manifest=new StringBuilder(Digest(headerJson)).Append('\n');
        foreach(var (id,e) in entries)manifest.Append(id).Append(':').Append(e.Hash).Append('\n');
        return new(Digest(manifest.ToString()),headerJson,entries,patch.Proof,bytes,carouselViews,patch.ColdEvidence);
    }
    // A verified native Rating-only change has no history, resume, membership
    // or MAL dependency. Preserve the MAL rating used by anime carousel facts.
    // Seasons have no root card; their own search/facts record still changes.
    internal static JsonElement? NativeRatingRow(UnitedCatalogEntry entry,double? rating,bool known)
    {
        if(rating.HasValue&&(!double.IsFinite(rating.Value)||rating.Value<=0||rating.Value>10))return null;
        var row=JsonNode.Parse(entry.Json)!.AsObject();
        var type=row["type"]?.GetValue<string>();
        if(type is not ("Movie" or "Series" or "Season")||row["nativeType"]?.GetValue<string>()!=type)return null;
        var anime=row["anime"]?.GetValue<bool>();if(!anime.HasValue)return null;
        row["rating"]=JsonSerializer.SerializeToNode(rating);row["rating_known"]=known;
        if(row["card"] is JsonObject card)card["userRating"]=JsonSerializer.SerializeToNode(rating);
        else if(type!="Season")return null;
        if(row["cardVariants"] is JsonObject variants)foreach(var variant in variants)
        {
            if(variant.Value is not JsonObject c)return null;
            c["userRating"]=JsonSerializer.SerializeToNode(rating);
        }
        if(!anime.Value&&row["facts"] is JsonObject facts){facts["rating"]=JsonSerializer.SerializeToNode(rating);facts["rating_known"]=known;}
        return JsonSerializer.SerializeToElement(row);
    }
    private static bool SameUnitedStructure(JsonObject a,JsonObject b,bool refreshMetadata=false)
    {
        JsonObject Structure(JsonObject row)
        {
            var copy=row.DeepClone().AsObject();
            foreach(var field in new[]{"rating","rating_known","favorite","last_played","remaining","progress_percent","watch_status","facts","watch","localWatch","history","plannedAt"})copy.Remove(field);
            if(refreshMetadata)foreach(var field in new[]{"title","search_titles","year","air_year","air_season","plot","kind","genres","mal_id","season_number","has_image","date_added","community_rating","duration_minutes"})copy.Remove(field);
            void StripCard(JsonObject target){target.Remove("userRating");target.Remove("positionTicks");target.Remove("watchStatus");
                if(refreshMetadata)foreach(var field in new[]{"title","year","format","description","genres","malId","hasPrimary","serverId"})target.Remove(field);}

            if(copy["card"] is JsonObject rootCard)StripCard(rootCard);
            if(copy["cardVariants"] is JsonObject variants)foreach(var value in variants)if(value.Value is JsonObject variant)StripCard(variant);
            return copy;
        }
        return JsonNode.DeepEquals(Structure(a),Structure(b));
    }
    private static UnitedCatalogPacket Full(Snapshot s) => new(Schema,"full",null,s.Revision,s.HeaderJson,s.Entries.Count,s.Entries.Values.ToArray(),Array.Empty<string>()){CarouselViews=ViewDelta(s.CarouselViews,null),RemovedCarouselViews=s.CarouselViews is null?null:Array.Empty<string>()};
    // Compact delta is negotiated separately. Only object members are patched;
    // values are original canonical wire JSON, not re-serialized by JavaScript.
    private static UnitedHeaderEdit[]? HeaderDifference(string before,string after)
    {
        using var a=JsonDocument.Parse(before);using var b=JsonDocument.Parse(after);
        var edits=new List<UnitedHeaderEdit>();
        bool Walk(JsonElement old,JsonElement next,string[] path)
        {
            var prior=old.EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value,StringComparer.Ordinal);
            var current=next.EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value,StringComparer.Ordinal);
            foreach(var key in prior.Keys.Union(current.Keys,StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal))
            {
                if(!System.Text.RegularExpressions.Regex.IsMatch(key,"^[A-Za-z0-9_]+$"))return false;
                var member=path.Append(key).ToArray();var had=prior.TryGetValue(key,out var v);var has=current.TryGetValue(key,out var w);
                if(had&&has&&v.GetRawText()==w.GetRawText())continue;
                if(had&&has&&v.ValueKind==JsonValueKind.Object&&w.ValueKind==JsonValueKind.Object&&(member.SequenceEqual(new[]{"mal"})||member.SequenceEqual(new[]{"mal","entries"})||member.SequenceEqual(new[]{"mal","versions"})))
                {if(!Walk(v,w,member))return false;}
                else edits.Add(new(member,has?w.GetRawText():null));
                if(edits.Count>2048)return false;
            }
            return true;
        }
        if(!Walk(a.RootElement,b.RootElement,Array.Empty<string>())||edits.Count==0)return null;
        // If a large structural change is cheaper as a full header, use it.
        return JsonSerializer.Serialize(edits).Length<after.Length?edits.ToArray():null;
    }
    private static UnitedCatalogPacket Difference(Snapshot current,Snapshot? previous,string? requested,bool compactHeader=false,bool headerDelta=false)
    {
        if (requested==current.Revision)
            return new(Schema,"unchanged",requested,current.Revision,compactHeader?string.Empty:current.HeaderJson,current.Entries.Count,Array.Empty<UnitedCatalogEntry>(),Array.Empty<string>());
        if (previous is null || previous.Revision!=requested) return Full(current);
        var changed=current.Entries.Values.Where(e=>!previous.Entries.TryGetValue(e.Id,out var old)||old.Hash!=e.Hash).ToArray();
        var removed=previous.Entries.Keys.Where(id=>!current.Entries.ContainsKey(id)).ToArray();
        var edits=headerDelta&&compactHeader&&current.HeaderJson!=previous.HeaderJson?HeaderDifference(previous.HeaderJson,current.HeaderJson):null;
        return new(Schema,"delta",requested,current.Revision,compactHeader&&(current.HeaderJson==previous.HeaderJson||edits is not null)?string.Empty:current.HeaderJson,current.Entries.Count,changed,removed){HeaderEdits=edits,CarouselViews=ViewDelta(current.CarouselViews,previous.CarouselViews),RemovedCarouselViews=current.CarouselViews is null?null:(previous.CarouselViews?.Keys??Enumerable.Empty<string>()).Where(k=>!current.CarouselViews.ContainsKey(k)).ToArray()};
    }
    private const long BaselineBudget = 64L * 1024 * 1024;
    private static readonly object BaselineGate = new();
    private static readonly Dictionary<string,(Snapshot Snapshot,long Bytes,long Order)> Baselines = new(StringComparer.Ordinal);
    private static long BaselineBytes, BaselineOrder;
    private string BaselineKey(UnitedCatalogScope scope) => _directory+":"+scope.Key;
    private Snapshot? ReadBaseline(UnitedCatalogScope scope,string? revision=null)
    {
        lock(BaselineGate)
        {
            var prefix=BaselineKey(scope)+":";
            if(revision is not null)return Baselines.TryGetValue(prefix+revision,out var exact)?exact.Snapshot:null;
            return Baselines.Where(x=>x.Key.StartsWith(prefix,StringComparison.Ordinal)).OrderByDescending(x=>x.Value.Order).Select(x=>x.Value.Snapshot).FirstOrDefault();
        }
    }
    private void RememberBaseline(UnitedCatalogScope scope,Snapshot snapshot)
    {
        // Multiple devices may hold different generations. Keep at most three
        // per profile, within the SAME total RAM budget; they are delta bases,
        // not authorization leases. Count even shared strings conservatively.
        long bytes=2L*snapshot.HeaderJson.Length+2L*CarouselBytes(snapshot.CarouselViews)+snapshot.Entries.Values.Sum(e=>2L*e.Json.Length+512)+(snapshot.Proof?.EstimatedBytes??0)+2L*(snapshot.ColdEvidence?.Length??0);
        lock(BaselineGate)
        {
            var prefix=BaselineKey(scope)+":";var key=prefix+snapshot.Revision;
            if(Baselines.Remove(key,out var old))BaselineBytes-=old.Bytes;
            if(bytes>BaselineBudget)return;
            foreach(var stale in Baselines.Where(x=>x.Key.StartsWith(prefix,StringComparison.Ordinal)).OrderByDescending(x=>x.Value.Order).Skip(2).ToArray())
                if(Baselines.Remove(stale.Key,out var value))BaselineBytes-=value.Bytes;
            while(Baselines.Count>=8||BaselineBytes+bytes>BaselineBudget)
            {
                var oldest=Baselines.MinBy(x=>x.Value.Order);
                Baselines.Remove(oldest.Key);BaselineBytes-=oldest.Value.Bytes;
            }
            Baselines[key]=(snapshot,bytes,++BaselineOrder);BaselineBytes+=bytes;
        }
    }
    private UnitedCatalogPacket Reply(UnitedCatalogScope scope,Snapshot current,Snapshot? previous,string? revision,bool compactHeader,bool headerDelta) =>
        Difference(current,previous?.Revision==revision?previous:revision is null?null:ReadBaseline(scope,revision),revision,compactHeader,headerDelta);
    internal void ClearBaselines()
    {
        lock(BaselineGate)foreach(var key in Baselines.Keys.Where(k=>k.StartsWith(_directory+":",StringComparison.Ordinal)).ToArray())
            if(Baselines.Remove(key,out var old))BaselineBytes-=old.Bytes;
    }
    public async Task ClearAsync(CancellationToken cancel)
    {
        var acquired = 0;
        try
        {
            foreach (var gate in ScopeGates) { await gate.WaitAsync(cancel).ConfigureAwait(false); acquired++; }
            await DiskGate.WaitAsync(cancel).ConfigureAwait(false);
            try { ClearBaselines(); ClearDatabase(); }
            finally { DiskGate.Release(); }
        }
        finally { for (var i=acquired-1;i>=0;i--) ScopeGates[i].Release(); }
    }

    // Explicit first-device path. The validator checks the *current* caller's
    // access to all retained rows. Source freshness is deliberately deferred.
    // No disk write, no new proof, no projection and no retained credential.
    internal async Task<UnitedCatalogPacket?> TryReadStartupAsync(UnitedCatalogScope scope,int schemaVersion,
        Func<UnitedPatchBaseline,string?,CancellationToken,Task<bool>> verifyAccess,Func<bool> stillCurrent,
        CancellationToken cancel,Action<string,double>? observe=null)
    {
        if(schemaVersion!=Schema||scope.Server==Guid.Empty||scope.Profile==Guid.Empty)throw new ArgumentException("Invalid United startup scope");
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        var snapshot=ReadBaseline(scope);
        if(snapshot is null||!DiskHeadMatches(scope,snapshot.Revision))
        {
            observe?.Invoke(snapshot is null?"unitedStartupRamMiss":"unitedStartupRamHeadMiss",0);
            snapshot=await ReadAsync(scope,cancel,observe).ConfigureAwait(false);
        }
        else observe?.Invoke("unitedStartupRamHit",0);
        observe?.Invoke("unitedStartupDisk",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if(snapshot is null){observe?.Invoke("unitedStartupNoSnapshot",0);return null;}
        started=System.Diagnostics.Stopwatch.GetTimestamp();
        var allowed=await verifyAccess(new(snapshot.Entries,snapshot.HeaderJson),snapshot.ColdEvidence,cancel).ConfigureAwait(false);
        observe?.Invoke("unitedStartupAccess",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        cancel.ThrowIfCancellationRequested();
        if(!allowed||!DiskHeadMatches(scope,snapshot.Revision)||!stillCurrent())
        {observe?.Invoke(!allowed?"unitedStartupDenied":"unitedStartupHeadChanged",0);return null;}
        // Remember only as a comparison baseline. The next ordinary exchange
        // must independently verify freshness or compute the real delta.
        RememberBaseline(scope,snapshot);
        return Difference(snapshot,null,null,false,false) with {ReconciliationPending=true};
    }

    // Only overlapping requests with the exact authenticated scope and
    // credential may share work. No completed response is an access lease.
    private static readonly object FlightsGate = new();
    private static readonly Dictionary<string,Task<(Snapshot Current, Snapshot? Previous)>> Flights = new(StringComparer.Ordinal);

    private async Task<(Snapshot Current, Snapshot? Previous)> ProjectAsync(UnitedCatalogScope scope,
        Func<CancellationToken,Task<UnitedCatalogProjection>> readCurrentAuthorizedProjection,CancellationToken cancel,
        Func<IUnitedCatalogProof,CancellationToken,Task<bool>>? verifyUnchanged,
        Func<IUnitedCatalogProof,CancellationToken,Task<UnitedWatchlistPatch?>>? patchWatchlist,
        Func<IUnitedCatalogProof,UnitedPatchBaseline,CancellationToken,Task<UnitedWatchlistPatch?>>? patchPrivateRows,Func<bool>? stillCurrent=null,
        Func<string,CancellationToken,Task<IUnitedCatalogProof?>>? recoverColdProof=null,Action<string,double>? observe=null,
        Func<string,UnitedPatchBaseline,CancellationToken,Task<UnitedWatchlistPatch?>>? patchColdRows=null)
    {
        var gate=ScopeGates[(int)((uint)scope.GetHashCode()% (uint)ScopeGates.Length)];
        var waitStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        observe?.Invoke("unitedScopeWait",System.Diagnostics.Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds);
        try
        {
            if(stillCurrent is not null&&!stillCurrent())throw new InvalidOperationException("United background generation changed");
            var previous=ReadBaseline(scope);
            if(previous is null)
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                previous=await ReadAsync(scope,cancel,observe).ConfigureAwait(false);
                observe?.Invoke("unitedDiskRead",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            // Disk evidence is only a comparison baseline. The source adapter
            // must revalidate it against the current caller before any publication.
            var coldValidated=false;
            if(previous is {Proof:null,ColdEvidence:{ } evidence}&&verifyUnchanged is not null&&recoverColdProof is not null)
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                var liveProof=await recoverColdProof(evidence,cancel).ConfigureAwait(false);
                observe?.Invoke(liveProof is null?"unitedColdRejected":"unitedColdReuse",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if(liveProof is not null){previous=previous with {Proof=liveProof};coldValidated=true;}
            }
            if(previous?.Proof is { } proof && verifyUnchanged is not null && (coldValidated||await verifyUnchanged(proof,cancel).ConfigureAwait(false)))
            {
                var currentTime=DateTimeOffset.UtcNow;
                var next=CarouselDue(previous.HeaderJson,currentTime)?RefreshCarouselSnapshot(previous,cancel):previous;
                if(next.Revision!=previous.Revision||!DiskHeadMatches(scope,previous.Revision))
                {
                    var savedNext=await SaveAsync(scope,next,cancel,previous,observe:observe).ConfigureAwait(false);
                    if(!savedNext)observe?.Invoke("unitedSaveFailed",0);
                    RememberBaseline(scope,previous);RememberBaseline(scope,next);
                }
                if(coldValidated)RememberBaseline(scope,next);
                cancel.ThrowIfCancellationRequested();return (next,previous);
            }
            if(previous?.Proof is not null&&verifyUnchanged is not null)observe?.Invoke("unitedProofRejected",0);
            else if(previous is {Proof:null})observe?.Invoke("unitedProofAbsent",0);
            Snapshot? current=null;
            if(previous is {Proof:null,ColdEvidence:{ } cold}&&patchColdRows is not null)
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                var patch=await patchColdRows(cold,new(previous.Entries,previous.HeaderJson),cancel).ConfigureAwait(false);
                if(patch is not null)current=PatchWatchlist(scope,previous,patch,cancel);
                observe?.Invoke(current is not null?"unitedColdPatch":"unitedColdPatchRejected",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            if(current is null&&previous?.Proof is { } patchProof)
            {
                var patchStarted=System.Diagnostics.Stopwatch.GetTimestamp();
                var patch=patchPrivateRows is not null
                    ? await patchPrivateRows(patchProof,new(previous.Entries,previous.HeaderJson),cancel).ConfigureAwait(false)
                    : patchWatchlist is not null?await patchWatchlist(patchProof,cancel).ConfigureAwait(false):null;
                if(patch is not null)current=PatchWatchlist(scope,previous,patch,cancel);
                if(patchPrivateRows is not null||patchWatchlist is not null)observe?.Invoke(current is not null?"unitedPrivatePatchApplied":"unitedPrivatePatchRejected",System.Diagnostics.Stopwatch.GetElapsedTime(patchStarted).TotalMilliseconds);
            }
            if(current is null)
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                var projected=await readCurrentAuthorizedProjection(cancel).ConfigureAwait(false);
                observe?.Invoke("unitedProjection",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                started=System.Diagnostics.Stopwatch.GetTimestamp();
                current=Build(scope,projected,cancel,previous);
                observe?.Invoke("unitedBuild",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                observe?.Invoke(current.ColdEvidence is null?"unitedEvidenceMissing":"unitedEvidenceCreated",0);
            }
            if(stillCurrent is not null&&!stillCurrent())throw new InvalidOperationException("United background generation changed");
            if(previous?.Revision!=current.Revision||!DiskHeadMatches(scope,current.Revision))
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                var saved=await SaveAsync(scope,current,cancel,previous,stillCurrent,observe).ConfigureAwait(false);
                observe?.Invoke("unitedSave",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if(!saved)observe?.Invoke("unitedSaveFailed",0);
                if(stillCurrent is not null&&(!saved||!stillCurrent()))throw new IOException("United background save superseded or failed");
                if(previous is not null)RememberBaseline(scope,previous);RememberBaseline(scope,current);
            }
            else
            {
                // A new validation baseline may be produced even when the
                // catalogue revision itself did not change. Do not rewrite rows.
                if(current.ColdEvidence!=previous?.ColdEvidence)
                    await SaveColdEvidenceAsync(scope,current,cancel,stillCurrent).ConfigureAwait(false);
                RememberBaseline(scope,current);
            }
            cancel.ThrowIfCancellationRequested();return (current,previous);
        }
        finally{gate.Release();}
    }

    internal async Task<(string Revision,int Count,int IncompatibleLibraries)> PrepareDurableAsync(UnitedCatalogScope scope,Func<CancellationToken,Task<UnitedCatalogProjection>> build,CancellationToken cancel,Func<bool>? stillCurrent=null,bool stageReadIndices=false
#if UNITED_ENGINE_DEVELOPMENT
        ,Func<global::MisioFlix.United.Development.MalLinkObservation?>? observeMalLink=null
#endif
        )
    {
#if UNITED_ENGINE_DEVELOPMENT
        Func<bool>? observation=null;
        global::MisioFlix.United.Development.OwnedSourceObservation? ownedBefore=null;
        global::MisioFlix.United.Development.MalLinkObservation? malLink=null;
        global::MisioFlix.United.Development.MalArchiveObservation? malBefore=null;
        global::MisioFlix.United.Development.PreparationJournalState? journal=null;
        global::MisioFlix.United.Development.ProducerSourceObservation? producer=null;
        var engineScope=new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile);
        if(stageReadIndices)
        {
            // New profiles may not have received an event yet. Register
            // before capturing the immutable observation and journal state.
            new global::MisioFlix.United.Development.EngineStore(DatabasePath).Register(engineScope);
            observation=MisioFlixUnitedChanges.CaptureEngineObservationGuard(scope.Server);
            if(observation is null)throw new IOException("United experimental observation unavailable");
            malLink=observeMalLink?.Invoke();
            if(malLink is null)throw new IOException("United MAL link observation unavailable");
            using var db=OpenDatabase(false);using var tx=db.BeginTransaction(deferred:true);
            journal=global::MisioFlix.United.Development.EngineStore.CapturePreparationJournal(db,tx,engineScope);
            ownedBefore=global::MisioFlix.United.Development.EngineStore.ObserveOwnedSources(db,tx,
                new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile),cancel);
            malBefore=global::MisioFlix.United.Development.EngineStore.ObserveMalArchive(db,tx,
                new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile),malLink.Account,cancel);
            if(!observation())throw new IOException("United experimental observation superseded");
            if(ownedBefore is null||malBefore is null)
                throw new IOException("United owned or MAL source observation incomplete");
        }
#endif
#if UNITED_ENGINE_DEVELOPMENT
        // Capture evidence from the very projection handed to Build, not a
        // separately sampled input or a reused RAM/disk comparison proof.
        async Task<UnitedCatalogProjection> ObservedBuild(CancellationToken ct)
        {
            var projected=await build(ct).ConfigureAwait(false);
            if(stageReadIndices)
                producer=projected.ObservedSources??throw new IOException("United preparation producer evidence missing");
            return projected;
        }
        var result=await ProjectAsync(scope,ObservedBuild,cancel,null,null,null,stillCurrent).ConfigureAwait(false);
#else
        var result=await ProjectAsync(scope,build,cancel,null,null,null,stillCurrent).ConfigureAwait(false);
#endif
        var gate=ScopeGates[(int)((uint)scope.GetHashCode()%(uint)ScopeGates.Length)];
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await DiskGate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                var saved=await ReadAsync(scope,cancel).ConfigureAwait(false);
                if(stillCurrent is not null&&!stillCurrent())throw new IOException("United background generation changed after save");
                if(saved?.Revision!=result.Current.Revision)throw new IOException("Nie potwierdzono trwałego zapisu United.");
#if UNITED_ENGINE_DEVELOPMENT
                // Explicit administrator preparation only, never on a normal
                // navigation, background refresh or unchanged sync.
                if(stageReadIndices)
                {
                    if(observation is null||ownedBefore is null||malLink is null||malBefore is null||journal is null||producer is null)
                        throw new IOException("United experimental observation incomplete");
                    if(!observation())throw new IOException("United experimental observation superseded");
                    var currentMalLink=observeMalLink?.Invoke();
                    if(!observation())throw new IOException("United experimental observation superseded");
                    if(currentMalLink is null)throw new IOException("United MAL link observation unavailable");
                    if(currentMalLink!=malLink)throw new IOException("United MAL link observation changed");
                    using(var headerCheck=JsonDocument.Parse(saved.HeaderJson))
                    {
                        if(!malLink.MatchesHeader(headerCheck.RootElement))throw new IOException("United MAL connection differs from projection");
                        if(ArrayField(headerCheck.RootElement,"legacyLibraries").Length!=0)
                            throw new IOException("United incompatible libraries cannot supply complete preparation receipts");
                    }
                    // File reads are outside the writer transaction. The ingress
                    // guard covers managed account changes while SQLite is held.
                    using var db=OpenDatabase(true);using var tx=db.BeginTransaction(deferred:false);
                    if(!observation()||global::MisioFlix.United.Development.EngineStore.CapturePreparationJournal(db,tx,engineScope)!=journal)
                        throw new IOException("United experimental observation or journal superseded");
                    var ownedAfter=global::MisioFlix.United.Development.EngineStore.ObserveOwnedSources(db,tx,
                        new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile),cancel);
                    if(!ownedBefore.Matches(ownedAfter))throw new IOException("United owned source observation changed");
                    var malAfter=global::MisioFlix.United.Development.EngineStore.ObserveMalArchive(db,tx,
                        new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile),malLink.Account,cancel);
                    if(malBefore!=malAfter)throw new IOException("United MAL archive observation changed");
                    // Still only unsealed staging: do not persist these digests
                    // as authoritative projection checkpoints or a read anchor.
                    global::MisioFlix.United.Development.EngineStore.StageUnsealedReadIndices(db,tx,
                        new global::MisioFlix.United.Development.Scope(scope.Server,scope.Profile),
                        saved.Revision,saved.HeaderJson,saved.Entries.Count,cancel);
                    var privateInput=producer.Private??throw new IOException("United private consumption missing");
                    var headerJson=JsonSerializer.Deserialize<JsonElement>(saved.HeaderJson);
                    var projectedRows=saved.Entries.Values.Select(x=>x.Json);
                    var consumption=global::MisioFlix.United.Development.EngineStore.VerifyPrivateProjectionConsumption(db,tx,engineScope,
                        headerJson,projectedRows,privateInput,malLink,malAfter!,cancel);
                    var historyPreferences=global::MisioFlix.United.Development.EngineStore.VerifyHistoryPreferencesConsumption(db,tx,engineScope,
                        headerJson,projectedRows,privateInput.HistoryPreferences??throw new IOException("United history preferences consumption missing"),cancel);
                    IEnumerable<JsonElement> RowElements()
                    {
                        foreach(var json in projectedRows){cancel.ThrowIfCancellationRequested();yield return JsonSerializer.Deserialize<JsonElement>(json);}
                    }
                    var collections=global::MisioFlix.United.Development.CollectionProjectionConsumption.Check(RowElements(),
                        privateInput.Collections??throw new IOException("United collection consumption missing"),cancel)
                        ??throw new IOException("United projected collection values differ from observed source");
                    var recommendations=global::MisioFlix.United.Development.EngineStore.VerifyRecommendationConsumption(db,tx,engineScope,
                        headerJson,RowElements(),privateInput.Recommendations??throw new IOException("United recommendation consumption missing"),cancel);
                    var viewing=global::MisioFlix.United.Development.EngineStore.VerifyViewingConsumption(db,tx,engineScope,
                        headerJson,RowElements(),privateInput.Viewing??throw new IOException("United viewing consumption missing"),malLink.Account,cancel);
                    var resumeHistory=global::MisioFlix.United.Development.EngineStore.VerifyResumeHistoryConsumption(db,tx,engineScope,
                        producer.ResumeHistory??throw new IOException("United resume history proof missing"),cancel);
                    var receipt=global::MisioFlix.United.Development.EngineStore.ComposePreparationReceipt(
                        journal,saved.Revision,saved.Entries.Count,ownedBefore,malLink,malBefore,producer,consumption with
                        {HistoryPreferences=historyPreferences,Collections=collections,Recommendations=recommendations,Viewing=viewing,ResumeHistory=resumeHistory});
                    global::MisioFlix.United.Development.EngineStore.WritePreparationReceipt(db,tx,receipt,cancel,observation);
                    cancel.ThrowIfCancellationRequested();
                    if(!observation())throw new IOException("United experimental observation superseded");
                    tx.Commit();
                }
#endif
                using var header=JsonDocument.Parse(saved.HeaderJson);
                return (saved.Revision,saved.Entries.Count,ArrayField(header.RootElement,"legacyLibraries").Count());
            }
            finally{DiskGate.Release();}
        }
        finally{gate.Release();}
    }
#if UNITED_ENGINE_DEVELOPMENT
    internal bool SynchronizeEngineRegistry(Guid server,IReadOnlyCollection<Guid> profiles,Func<bool> stillCurrent,CancellationToken cancel)
        =>new global::MisioFlix.United.Development.EngineStore(DatabasePath).SynchronizeFullServerRegistry(server,profiles,stillCurrent,cancel);

     internal global::MisioFlix.United.Development.State SharedPreparationState(Guid server)
        =>new global::MisioFlix.United.Development.EngineStore(DatabasePath).GetState(new(server,Guid.Empty));
    internal async Task<(global::MisioFlix.United.Development.SharedFamilyStageSummary Family,global::MisioFlix.United.Development.PrivateDependencyStageSummary[] Private,global::MisioFlix.United.Development.SharedExternalSummary External,global::MisioFlix.United.Development.PreparationSourceReceipt[] Receipts,global::MisioFlix.United.Development.PreparationCoverageSummary Coverage,global::MisioFlix.United.Development.FinalPreparationAudit Audit,global::MisioFlix.United.Development.CheckpointPublicationGate PublicationGate,bool PublicationBaselineCaptured,global::MisioFlix.United.Development.OwnedPublicationSummary OwnedPublication,global::MisioFlix.United.Development.NativeMalPublicationSummary NativeMalPublication,global::MisioFlix.United.Development.CombinedPublicationSummary CombinedPublication,global::MisioFlix.United.Development.ExternalPublicationSummary ExternalPublication,global::MisioFlix.United.Development.PreparedSourceRecheck SourceRecheck)> StageSharedFamilyAsync(
        global::MisioFlix.United.Development.SharedFamilyInventory inventory,global::MisioFlix.United.Development.SharedExternalInventory external,global::MisioFlix.United.Development.FinalExternalObservation finalExternal,global::MisioFlix.United.Development.State expected,
        IReadOnlyDictionary<Guid,string> profiles,Func<bool> stillCurrent,CancellationToken cancel,
        IReadOnlyDictionary<Guid,string> nativeFields,IReadOnlyDictionary<Guid,string> repeatedFields,global::MisioFlix.United.Development.NfoWatcherCoverage watchers,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.ResumeVisibilityEvidence> resumeVisibility,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.NativeResumeReplayOutput> repeatedResume,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.ResumeHistoryProof> repeatedResumeHistory,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.PendingMalReplay> repeatedPending,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.MalLinkObservation> repeatedMalLinks,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.PreparationAccessObservation> repeatedPolicies,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.NativeFamilyEvidence> repeatedFamilies,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.NativeListingEvidence> repeatedListings,
        IReadOnlyDictionary<Guid,global::MisioFlix.United.Development.SharedMetadataReplay> repeatedMetadata,
        IReadOnlyDictionary<Guid,string> coreFields,IReadOnlyCollection<global::MisioFlix.United.Development.LanguageSourceRow> finalLanguageRows)
    {
        await DiskGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            using var db=OpenDatabase(true);using var tx=db.BeginTransaction(deferred:false);
            var externalMaterial=external.BuildPublicationMaterial(inventory,finalExternal,finalLanguageRows,cancel);
            var result=global::MisioFlix.United.Development.EngineStore.StageSharedFamilyInventory(db,tx,inventory,expected,profiles,cancel,stillCurrent);
            var metadata=global::MisioFlix.United.Development.EngineStore.StageNativeMetadata(db,tx,inventory,expected,nativeFields,repeatedFields,cancel,stillCurrent);
            var privateMaps=profiles.OrderBy(x=>x.Key).Select(x=>global::MisioFlix.United.Development.EngineStore.StagePrivateDependencies(db,tx,
                new(inventory.Scope.Server,x.Key),x.Value,expected,cancel,stillCurrent)).ToArray();
            cancel.ThrowIfCancellationRequested();
            if(!stillCurrent())throw new IOException("United shared family preparation superseded");
            var sharedExternal=global::MisioFlix.United.Development.EngineStore.StageSharedExternalInventory(db,tx,external,expected,profiles,cancel,stillCurrent);
            cancel.ThrowIfCancellationRequested();
            if(!stillCurrent())throw new IOException("United shared external preparation superseded");
            // All profile receipts and coverage counters come from this same
            // snapshot, not independent post-commit reads across generations.
            var receipts=profiles.OrderBy(x=>x.Key).Select(x=>
                global::MisioFlix.United.Development.EngineStore.ReadMatchingPreparationReceipt(db,tx,new(inventory.Scope.Server,x.Key))
                ??throw new IOException("United private consumption receipt missing or superseded")).ToArray();
            global::MisioFlix.United.Development.EngineStore.VerifyRepeatedAccessPolicies(inventory.Scope.Server,receipts,repeatedPolicies,cancel);
            global::MisioFlix.United.Development.EngineStore.VerifyRepeatedNativeFamilies(inventory.Scope.Server,receipts,repeatedFamilies,cancel);
            global::MisioFlix.United.Development.EngineStore.VerifyRepeatedNativeListings(inventory.Scope.Server,receipts,repeatedListings,cancel);
            if(resumeVisibility.Count!=profiles.Count||!resumeVisibility.Keys.ToHashSet().SetEquals(profiles.Keys))
                throw new IOException("United resume visibility profile coverage differs");
            if(repeatedResume.Count!=profiles.Count||!repeatedResume.Keys.ToHashSet().SetEquals(profiles.Keys))
                throw new IOException("United native resume recheck profile coverage differs");
            if(repeatedResumeHistory.Count!=profiles.Count||!repeatedResumeHistory.Keys.ToHashSet().SetEquals(profiles.Keys))
                throw new IOException("United final resume history replay profile coverage differs");
            if(repeatedPending.Count!=profiles.Count||!repeatedPending.Keys.ToHashSet().SetEquals(profiles.Keys))
                throw new IOException("United final pending MAL replay profile coverage differs");
            if(repeatedMalLinks.Count!=profiles.Count||!repeatedMalLinks.Keys.ToHashSet().SetEquals(profiles.Keys))
                throw new IOException("United final MAL link profile coverage differs");
            if(repeatedMetadata.Count!=profiles.Count||!repeatedMetadata.Keys.ToHashSet().SetEquals(profiles.Keys))
                throw new IOException("United shared metadata replay profile coverage differs");
            var sharedSources=new List<global::MisioFlix.United.Development.FinalSharedMetadataConsumption>();
            var outputSources=new List<global::MisioFlix.United.Development.FinalOutputConsumption>();
            foreach(var receipt in receipts)
            {
                global::MisioFlix.United.Development.EngineStore.VerifyCurrentPrivateSources(db,tx,receipt,
                    repeatedMalLinks[receipt.Scope.Profile]??throw new IOException("United final MAL link missing"),cancel);
                // The exact independently replayed output is verified below
                // against the stored header and the authorized normalized rows.
                global::MisioFlix.United.Development.ResumeVisibilityEvidence.Verify(receipt.Scope,receipt.Consumption?.ResumeVisibility,
                    resumeVisibility[receipt.Scope.Profile]);
                if(receipt.Revision!=profiles[receipt.Scope.Profile]||receipt.Journal.Shared!=expected)
                    throw new IOException("United private consumption receipt missing or superseded");
                sharedSources.Add(global::MisioFlix.United.Development.EngineStore.VerifySharedMetadataConsumption(db,tx,receipt,coreFields,cancel,repeatedMetadata[receipt.Scope.Profile]));
                outputSources.Add(global::MisioFlix.United.Development.EngineStore.VerifyFinalOutputConsumption(db,tx,receipt,
                    repeatedResumeHistory[receipt.Scope.Profile],repeatedResume[receipt.Scope.Profile],repeatedPending[receipt.Scope.Profile],cancel));
            }
            cancel.ThrowIfCancellationRequested();
            if(!stillCurrent())throw new IOException("United shared external preparation superseded");
            var materials=global::MisioFlix.United.Development.EngineStore.ObservePublicationMaterials(db,tx,inventory,nativeFields,repeatedFields,receipts,repeatedMalLinks,externalMaterial,cancel);
            var coverage=global::MisioFlix.United.Development.EngineStore.SummarizePreparationCoverage(inventory.Scope.Server,profiles,receipts,
                result,sharedExternal,metadata,watchers,privateMaps,outputSources,sharedSources);
            var audit=global::MisioFlix.United.Development.EngineStore.SealFinalPreparation(db,tx,inventory,external,expected,profiles,nativeFields,
                metadata,receipts,privateMaps,watchers,coverage,materials.Candidates,cancel,stillCurrent);
            cancel.ThrowIfCancellationRequested();
            if(!stillCurrent())throw new IOException("United final preparation superseded");
            var inspection=global::MisioFlix.United.Development.EngineStore.CapturePreparedPublication(db,tx,inventory.Scope.Server,profiles.Keys.ToArray(),cancel);
            var publication=inspection.Gate;
            if(!stillCurrent())throw new IOException("United final preparation superseded");
            if(!publication.ManifestCurrent||publication.PublicationAllowed||publication.Fingerprint!=audit.Fingerprint)
                throw new IOException("United checkpoint publication gate inconsistent");
            if(profiles.Count<=global::MisioFlix.United.Development.EngineStore.FullServerProfileLimit&&inspection.Baseline is null)
                throw new IOException("United checkpoint publication baseline inconsistent");
            tx.Commit();
            // The final publication preflight is intentionally a separate
            // committed SQLite snapshot. No new source writes/checkpoints,
            // no lock inversion or native I/O under the DiskGate.
            using var replayDb=OpenDatabase(false);
            using var replayTx=replayDb.BeginTransaction(deferred:true);
            var sourceRecheck=global::MisioFlix.United.Development.EngineStore.RecheckPreparedSources(replayDb,replayTx,
                inventory,nativeFields,repeatedFields,externalMaterial,repeatedMalLinks,profiles,audit.Fingerprint,cancel,stillCurrent);
            replayTx.Commit();
            if(!stillCurrent())throw new IOException("United publication source recheck superseded");
            return (result,privateMaps,sharedExternal,receipts,coverage,audit,publication,inspection.Baseline is not null,materials.Owned,materials.NativeMal,materials.Combined,materials.External,sourceRecheck);
        }
        finally{DiskGate.Release();}
    }
#endif
    internal bool IsDurable(UnitedCatalogScope scope,string revision)=>DiskHeadMatches(scope,revision);
    public async Task<UnitedCatalogPacket> ExchangeAsync(UnitedCatalogScope authenticatedScope,int schemaVersion,string? revision,
        Func<CancellationToken,Task<UnitedCatalogProjection>> readCurrentAuthorizedProjection,CancellationToken cancel,
        string? credentialFingerprint = null, bool fresh = false, Func<CancellationToken,Task>? verifyJoinedAccess = null, Func<IUnitedCatalogProof,CancellationToken,Task<bool>>? verifyUnchanged = null, bool compactHeader = false,
        Func<IUnitedCatalogProof,CancellationToken,Task<UnitedWatchlistPatch?>>? patchWatchlist = null,
        Func<IUnitedCatalogProof,UnitedPatchBaseline,CancellationToken,Task<UnitedWatchlistPatch?>>? patchPrivateRows = null,
        Func<IUnitedCatalogProof?,bool>? verifyPublication = null,bool headerDelta=false,
        Func<string,CancellationToken,Task<IUnitedCatalogProof?>>? recoverColdProof=null,Action<string,double>? observe=null,
        Func<string,UnitedPatchBaseline,CancellationToken,Task<UnitedWatchlistPatch?>>? patchColdRows=null)
    {
        if(schemaVersion!=Schema||revision is not null&&!Hash(revision))throw new ArgumentException("Invalid United request");
        if(authenticatedScope.Server==Guid.Empty||authenticatedScope.Profile==Guid.Empty)throw new UnauthorizedAccessException("Missing authenticated scope");
        ArgumentNullException.ThrowIfNull(readCurrentAuthorizedProjection);
        if(fresh||credentialFingerprint is null||!Hash(credentialFingerprint)||verifyJoinedAccess is null)
        {
            if(fresh && credentialFingerprint is not null)lock(FlightsGate){Flights.Remove(_directory+":"+authenticatedScope.Key+":"+credentialFingerprint);}
            var own=await ProjectAsync(authenticatedScope,readCurrentAuthorizedProjection,cancel,verifyUnchanged,patchWatchlist,patchPrivateRows,recoverColdProof:recoverColdProof,observe:observe,patchColdRows:patchColdRows).ConfigureAwait(false);
            if(verifyPublication is not null&&!verifyPublication(own.Current.Proof))throw new InvalidOperationException("United generation changed before publication");
            return Reply(authenticatedScope,own.Current,own.Previous,revision,compactHeader,headerDelta);
        }
        var key=_directory+":"+authenticatedScope.Key+":"+credentialFingerprint;
        Task<(Snapshot Current, Snapshot? Previous)>? flight;
        TaskCompletionSource<(Snapshot Current, Snapshot? Previous)>? producer=null;
        lock(FlightsGate)
        {
            if(!Flights.TryGetValue(key,out flight)||flight.IsCompleted)
            {
                // Bound concurrent shared registrations, not the catalogue itself.
                if(Flights.Count<32){producer=new(TaskCreationOptions.RunContinuationsAsynchronously);flight=producer.Task;Flights[key]=flight;}
                else flight=null;
            }
        }
        if(flight is null)
        {
            var own=await ProjectAsync(authenticatedScope,readCurrentAuthorizedProjection,cancel,verifyUnchanged,patchWatchlist,patchPrivateRows,recoverColdProof:recoverColdProof,observe:observe,patchColdRows:patchColdRows).ConfigureAwait(false);
            if(verifyPublication is not null&&!verifyPublication(own.Current.Proof))throw new InvalidOperationException("United generation changed before publication");
            return Reply(authenticatedScope,own.Current,own.Previous,revision,compactHeader,headerDelta);
        }
        if(producer is not null)
        {
            try{producer.TrySetResult(await ProjectAsync(authenticatedScope,readCurrentAuthorizedProjection,cancel,verifyUnchanged,patchWatchlist,patchPrivateRows,recoverColdProof:recoverColdProof,observe:observe,patchColdRows:patchColdRows).ConfigureAwait(false));}
            catch(OperationCanceledException ex){producer.TrySetCanceled(ex.CancellationToken);}
            catch(Exception ex){producer.TrySetException(ex);}
            finally{lock(FlightsGate){if(Flights.TryGetValue(key,out var current)&&ReferenceEquals(current,flight))Flights.Remove(key);}}
        }
        var result=await flight.WaitAsync(cancel).ConfigureAwait(false);
        if(producer is null)await verifyJoinedAccess(cancel).ConfigureAwait(false);
        if(verifyPublication is not null&&!verifyPublication(result.Current.Proof))throw new InvalidOperationException("United generation changed before publication");
        return Reply(authenticatedScope,result.Current,result.Previous,revision,compactHeader,headerDelta);
    }
}
