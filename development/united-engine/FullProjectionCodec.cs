using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.MisioFlix.Services;
namespace MisioFlix.United.Development;

// Full production Build and materialization algorithms, isolated for testing.
// Parity check pins the source sections. Integration should extract/share
// these implementations instead of keeping duplicate algorithms.
internal static class FullProjectionCodec
{
    internal sealed record UnitedCatalogScope(Guid Server,Guid Profile);
    private sealed record UnitedCatalogProjection(UnitedCatalogScope Scope,JsonElement Header,IReadOnlyList<JsonElement> Rows,object? Proof=null,string? ColdEvidence=null);
    internal sealed record UnitedCatalogEntry(string Id,string Hash,string Json);
    internal sealed record Snapshot(string Revision,string HeaderJson,SortedDictionary<string,UnitedCatalogEntry> Entries,object? Proof=null,long WireBytes=0,IReadOnlyDictionary<string,string>? CarouselViews=null,string? ColdEvidence=null);
    public const int Schema = 1;
    public const int MaxRows = 60_000;
    public const long MaxSnapshotBytes = 128L * 1024 * 1024;
    internal const int MaxHeaderBytes = 4 * 1024 * 1024;
    private static string CanonicalNode(JsonNode? node)=>Canonical(JsonSerializer.SerializeToElement(node));

    internal static Snapshot Prepare(Scope scope,JsonElement header,IReadOnlyList<JsonElement> rows,DateTimeOffset now,CancellationToken cancel)
    {
        var target=new UnitedCatalogScope(scope.Server,scope.Profile);
        return Build(target,new(target,header,rows),cancel,at:now);
    }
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
    private static Snapshot Build(UnitedCatalogScope expected,UnitedCatalogProjection projection,CancellationToken cancel,Snapshot? previous=null,bool materialize=true,IReadOnlyDictionary<string,string>? storedViews=null,DateTimeOffset? at=null)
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
            var indexed=MaterializeCarouselHeader(headerJson,rows,entries,cancel,previous,at);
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
    internal const int MaxCarouselBytes=32*1024*1024;
    private const int MaxCarouselViews=16384;
    private static long CarouselBytes(IReadOnlyDictionary<string,string>? views)=>views?.Sum(x=>128L+Encoding.UTF8.GetByteCount(x.Key)+Encoding.UTF8.GetByteCount(x.Value))??0;
    // Use digests of raw key and member bytes rather than language-specific JSON
    // escaping. The manifest is unambiguous and sorted with ordinal UTF-16.
    private static string CarouselManifest(IReadOnlyDictionary<string,string> views)=>Digest(string.Concat(views.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>Digest(x.Key)+":"+Digest(x.Value)+"\n")));
    private static void ValidateExternalCarouselViews(JsonElement header,IReadOnlyDictionary<string,string>? views,IEnumerable<string> orderedIds,CancellationToken cancel)
    {
        var expected=CText(header,"carouselIndexHash");
        if(CGet(header,"carouselIndexHash").ValueKind==JsonValueKind.Undefined){Require(views is null,"Unexpected United carousel views");return;}
        Require(Hash(expected)&&views is not null&&views.Count<=MaxCarouselViews&&CarouselBytes(views)<=MaxCarouselBytes,"Invalid United carousel manifest");
        var sortedIds=orderedIds.OrderBy(id=>id,StringComparer.Ordinal).ToArray();
        var ids=sortedIds.ToHashSet(StringComparer.Ordinal);
        foreach(var (key,value) in views!)
        {
            cancel.ThrowIfCancellationRequested();Require(key.Length is >0 and <=20064,"Invalid United carousel key");
            using var doc=JsonDocument.Parse(value);var members=CarouselMembers(doc.RootElement,sortedIds);
            Require(members is not null&&members.All(ids.Contains)&&members.Distinct(StringComparer.Ordinal).Count()==members.Length,"Unauthorized United carousel member");
        }
        Require(CarouselManifest(views!)==expected,"United carousel manifest checksum mismatch");
    }
    private static JsonElement CGet(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)?v:default;
    private static string CText(JsonElement e,string key)=>CGet(e,key).ValueKind==JsonValueKind.String?CGet(e,key).GetString()!:"";
    private static bool CTrue(JsonElement e,string key)=>CGet(e,key).ValueKind==JsonValueKind.True;
    private static string[] CStrings(JsonElement e,string key)=>CGet(e,key).ValueKind==JsonValueKind.Array?CGet(e,key).EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).ToArray():Array.Empty<string>();
    private static double? CNumber(JsonElement value)
    {
        double n;
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetDouble(out n)&&double.IsFinite(n))return n;
        if(value.ValueKind==JsonValueKind.String&&value.GetString() is {Length:>0} s)
        {
            if(string.IsNullOrWhiteSpace(s))return 0;
            if(double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out n)&&double.IsFinite(n))return n;
        }
        return null;
    }
    private static string CGenre(string s)=>UnitedCarouselText.Normalize(s);
    private static bool CTrack(JsonElement row,string key)=>key switch
    {
        "pl_audio"=>CTrue(row,"pl_audio"),
        "other_audio"=>CTrue(row,"other_audio")||(CGet(row,"other_audio").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)&&CGet(row,"pl_audio").ValueKind==JsonValueKind.False,
        "pl_subtitles"=>CTrue(row,"pl_subtitles"),
        "other_subtitles" or "en_subtitles"=>CTrue(row,"en_subtitles"),
        _=>false
    };
    private static bool CLanguage(JsonElement row,string group,string mode)
    {
        var pl=group=="audio"?"pl_audio":"pl_subtitles";var other=group=="audio"?"other_audio":"en_subtitles";
        return mode switch {"pl"=>CTrack(row,pl),"other" or "original"=>CTrack(row,other),"both"=>CTrack(row,pl)&&CTrack(row,other),_=>true};
    }
    private static bool SameCarouselPredicate(JsonElement a,JsonElement b)
    {
        if(a.ValueKind!=JsonValueKind.Object||b.ValueKind!=JsonValueKind.Object)return false;
        var keys=a.EnumerateObject().Select(x=>x.Name).Concat(b.EnumerateObject().Select(x=>x.Name)).Distinct(StringComparer.Ordinal);
        return keys.Where(k=>k is not ("name" or "sort" or "hidden")).All(k=>SameField(a,b,k));
    }
    private static bool SameField(JsonElement a,JsonElement b,string key){var x=CGet(a,key);var y=CGet(b,key);return x.ValueKind==y.ValueKind&&(x.ValueKind==JsonValueKind.Undefined||x.GetRawText()==y.GetRawText());}
    private static TimeZoneInfo CarouselZone()
    {
        try{return TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");}
        catch(TimeZoneNotFoundException){return TimeZoneInfo.Local;}
        catch(InvalidTimeZoneException){return TimeZoneInfo.Local;}
    }
    private static DateTimeOffset? CPlayed(JsonElement fact)
    {
        var value=CText(fact,"last_played");
        return DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var parsed)?DateTimeOffset.FromUnixTimeMilliseconds(parsed.ToUnixTimeMilliseconds()):null;
    }
    private static bool CTemporal(JsonElement def)=>CGet(CGet(def,"ranges"),"days").ValueKind==JsonValueKind.Array;
    private static double? CDays(DateTimeOffset? played,DateTimeOffset now)=>played.HasValue?Math.Max(0,Math.Floor((now-played.Value).TotalDays)):null;
    private static long? CNextBoundary(JsonElement def,JsonElement row,DateTimeOffset now)
    {
        var range=CGet(CGet(def,"ranges"),"days");if(range.ValueKind!=JsonValueKind.Array||range.GetArrayLength()!=2)return null;
        var played=CPlayed(CGet(row,"facts"));if(!played.HasValue)return null;
        long? next=null;
        void Add(double day)
        {
            if(day<=0||!double.IsFinite(day)||day>3_652_058)return;
            try{var at=played.Value.AddDays(day);if(at>now){var ms=at.ToUnixTimeMilliseconds();if(next is null||ms<next.Value)next=ms;}}catch(ArgumentOutOfRangeException){}
        }
        if(CNumber(range[0]) is double min)Add(Math.Ceiling(min));
        if(CNumber(range[1]) is double max)Add(Math.Floor(max)+1);
        return next;
    }
    private static string[]? CarouselMembers(JsonElement value,string[] orderedIds)
    {
        if(value.ValueKind==JsonValueKind.Array)
        {
            if(value.EnumerateArray().Any(v=>v.ValueKind!=JsonValueKind.String))return null;
            return value.EnumerateArray().Select(v=>v.GetString()!).ToArray();
        }
        if(value.ValueKind!=JsonValueKind.String||value.GetString() is not { } text||!text.StartsWith("b1:",StringComparison.Ordinal))return null;
        var ids=orderedIds;var encoded=text[3..];
        if(encoded.Any(c=>!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))return null;
        try
        {
            var standard=encoded.Replace('-','+').Replace('_','/');var bits=Convert.FromBase64String(standard.PadRight((standard.Length+3)/4*4,'='));
            if(bits.Length!=(ids.Length+7)/8||Base64Url(bits)!=encoded||ids.Length%8!=0&&(bits[^1]>> (ids.Length%8))!=0)return null;
            return ids.Where((_,i)=>(bits[i/8]&(1<<(i%8)))!=0).ToArray();
        }
        catch(FormatException){return null;}
    }
    private static string Base64Url(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    private static bool CarouselDue(string json,DateTimeOffset now)
    {
        using var doc=JsonDocument.Parse(json);var due=CGet(doc.RootElement,"carouselNextCheck");
        return due.ValueKind==JsonValueKind.Number&&due.TryGetInt64(out var at)&&at<=now.ToUnixTimeMilliseconds();
    }
    private static bool CCustom(JsonElement def,JsonElement row,bool anime,HashSet<string> genres,JsonElement[] seasons,HashSet<string> pending,DateTimeOffset now)
    {
        var fact=CGet(row,"facts");if(fact.ValueKind!=JsonValueKind.Object)return false;
        var type=CText(row,"type");var kind=anime?"anime":type=="Movie"?"movie":type=="Series"?"series":"";
        if(CGet(def,"kinds").ValueKind==JsonValueKind.Array?!CStrings(def,"kinds").Contains(kind):CText(def,"kind") is not ("" or "all")&&CText(def,"kind")!=kind)return false;
        var libraries=CStrings(def,"libraries");if(libraries.Length>0&&!CStrings(row,"library_ids").Any(libraries.Contains))return false;
        var g=CGet(def,"genres");var any=CStrings(g,"or");if(!CStrings(g,"and").All(genres.Contains)||CStrings(g,"not").Any(genres.Contains)||any.Length>0&&!any.Any(genres.Contains))return false;
        var status=CText(def,"status");var state=CText(fact,"watch_status");if(state=="watched")state="completed";
        var count=CNumber(CGet(fact,"completed_count"));if(status=="rewatch"?state!="started"||count is null||count<1:status is not ("" or "all")&&state!=status)return false;
        if(!CLanguage(row,"audio",CText(def,"audio"))||!CLanguage(row,"subtitles",CText(def,"subtitles")))return false;
        var planned=CGet(row,"plannedAt").ValueKind==JsonValueKind.String;
        if(CText(def,"planned")=="yes"&&!planned||CText(def,"planned")=="no"&&planned)return false;
        var favorite=CGet(fact,"favorite").ValueKind;if(CText(def,"favorite")=="yes"&&favorite!=JsonValueKind.True||CText(def,"favorite")=="no"&&favorite!=JsonValueKind.False)return false;
        if(CText(def,"pending")=="yes"&&!pending.Contains(CText(row,"id")))return false;
        if(CTrue(def,"unrated")&&(!CTrue(fact,"rating_known")||CGet(fact,"rating").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)))return false;
        var played=CPlayed(fact);
        var from=CText(def,"dateFrom");var to=CText(def,"dateTo");
        if(from!=""||to!="")
        {
            if(!played.HasValue)return false;
            var local=TimeZoneInfo.ConvertTime(played.Value,CarouselZone()).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if(from!=""&&string.CompareOrdinal(local,from)<0||to!=""&&string.CompareOrdinal(local,to)>0)return false;
        }
        if(CGet(def,"ranges") is {ValueKind:JsonValueKind.Object} ranges)foreach(var range in ranges.EnumerateObject())
        {
            if(range.Value.ValueKind!=JsonValueKind.Array||range.Value.GetArrayLength()!=2)continue;
            var min=CNumber(range.Value[0]);var max=CNumber(range.Value[1]);if(min is null&&max is null)continue;
            bool In(double? v)=>v.HasValue&&(!min.HasValue||v.Value>=min.Value)&&(!max.HasValue||v.Value<=max.Value);
            if(range.Name=="episode_count"&&CText(def,"episodeScope")=="season"&&type=="Series")
            {if(!seasons.Any(s=>In(CNumber(CGet(CGet(s,"facts"),"episode_count")))))return false;continue;}
            if(range.Name=="duration_minutes"&&type!="Movie"||(range.Name is "episode_count" or "season_count")&&type!="Series")return false;
            if(!In(range.Name=="rewatches"?(count.HasValue?Math.Max(0,count.Value-1):null):range.Name=="days"?CDays(played,now):CNumber(CGet(fact,range.Name))))return false;
        }
        return true;
    }
    // Rules are in the same profile header as the rows. The caller has already
    // verified access. No external/client-supplied membership IDs are accepted.
    private static (string Header,IReadOnlyDictionary<string,string>? Views) MaterializeCarouselHeader(string raw,IReadOnlyDictionary<string,JsonElement> rows,IReadOnlyDictionary<string,UnitedCatalogEntry> entries,CancellationToken cancel,Snapshot? previous=null,DateTimeOffset? at=null)
    {
        using var doc=JsonDocument.Parse(raw);var h=doc.RootElement;
        var header=JsonNode.Parse(raw)!.AsObject();header.Remove("carouselIndex");header.Remove("carouselNextCheck");header.Remove("carouselIndexHash");
        if(CGet(h,"carouselRules").ValueKind!=JsonValueKind.Object)return (CanonicalNode(header),null);
        var now=at??DateTimeOffset.UtcNow;long? nextCheck=null;
        var rules=CGet(h,"carouselRules");var libraries=CGet(h,"libraries").EnumerateArray().ToArray();
        var animeLibs=libraries.Where(l=>CText(l,"category")=="anime").Select(l=>CText(l,"id")).ToHashSet(StringComparer.Ordinal);
        var legacy=CStrings(h,"legacyLibraries").ToHashSet(StringComparer.Ordinal);
        bool Anime(JsonElement r)=>CTrue(r,"anime")||CStrings(r,"library_ids").Any(animeLibs.Contains);
        bool Root(JsonElement r)=>CText(r,"type") is "Movie" or "Series";
        bool Candidate(JsonElement r)=>Root(r)&&CText(r,"nativeType")!="Folder";
        var orderedIds=entries.Keys.OrderBy(id=>id,StringComparer.Ordinal).ToArray();
        var priorOrderedIds=previous?.Entries.Keys.OrderBy(id=>id,StringComparer.Ordinal).ToArray()??Array.Empty<string>();
        var positions=orderedIds.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i,StringComparer.Ordinal);
        using var priorDocument=previous is null?null:JsonDocument.Parse(previous.HeaderJson);
        var prior=priorDocument?.RootElement??default;
        var priorRules=CGet(prior,"carouselRules");var priorIndex=CGet(prior,"carouselIndex");
        var sameLibraryContext=CGet(prior,"libraries").ValueKind==JsonValueKind.Array&&CGet(prior,"libraries").GetRawText()==CGet(h,"libraries").GetRawText()&&SameField(prior,h,"legacyLibraries");
        var touched=new HashSet<string>(StringComparer.Ordinal);
        if(previous is not null&&sameLibraryContext&&(previous.CarouselViews is not null||priorIndex.ValueKind==JsonValueKind.Object))
        {
            foreach(var (id,entry) in entries)if(!previous.Entries.TryGetValue(id,out var old)||old.Hash!=entry.Hash)touched.Add(id);
            foreach(var id in previous.Entries.Keys)if(!entries.ContainsKey(id))touched.Add(id);
            // A changed season can change its parent's inherited genres,
            // season-count condition or episode-scope predicate.
            foreach(var id in touched.ToArray())
            {
                if(rows.TryGetValue(id,out var row)&&CText(row,"type")=="Season")touched.Add(CText(row,"parent_series_id"));
                if(previous.Entries.TryGetValue(id,out var old))
                {using var oldDoc=JsonDocument.Parse(old.Json);if(CText(oldDoc.RootElement,"type")=="Season")touched.Add(CText(oldDoc.RootElement,"parent_series_id"));}
            }
        }
        var seasons=rows.Values.Where(r=>CText(r,"type")=="Season"&&CGet(r,"facts").ValueKind==JsonValueKind.Object).GroupBy(r=>CText(r,"parent_series_id")).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var animeSeasons=rows.Values.Where(r=>CText(r,"type")=="Season"&&Anime(r)).GroupBy(r=>CText(r,"parent_series_id")).ToDictionary(g=>g.Key,g=>g.SelectMany(r=>CStrings(r,"genres")).ToArray(),StringComparer.Ordinal);
        var genres=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> Genres(JsonElement r)
        {
            var id=CText(r,"id");if(!genres.TryGetValue(id,out var set))genres[id]=set=CStrings(r,"genres").Concat(Anime(r)&&CText(r,"type")=="Series"?animeSeasons.GetValueOrDefault(id)??Array.Empty<string>():Array.Empty<string>()).Select(CGenre).ToHashSet(StringComparer.Ordinal);
            return set;
        }
        var pending=new HashSet<string>(StringComparer.Ordinal);var report=CGet(h,"pendingMal");
        if(CTrue(report,"connected")&&CGet(report,"items").ValueKind==JsonValueKind.Array)foreach(var p in CGet(report,"items").EnumerateArray())foreach(var key in new[]{"id","scopeId"})
        {var id=CText(p,key).Replace("-","").ToLowerInvariant();if(rows.TryGetValue(id,out var row)){pending.Add(id);var parent=CText(row,"parent_series_id");if(GuidN(parent))pending.Add(parent);}}
        var index=new Dictionary<string,string>(StringComparer.Ordinal);long budget=0;
        bool Add(string key,Func<JsonElement,bool> matches,bool sameRule=true)
        {
            cancel.ThrowIfCancellationRequested();
            var old=previous?.CarouselViews is { } priorViews&&priorViews.TryGetValue(key,out var savedView)?JsonSerializer.Deserialize<JsonElement>(savedView):CGet(priorIndex,key);IEnumerable<string> ids;
            if(sameRule&&sameLibraryContext&&previous is not null&&CarouselMembers(old,priorOrderedIds) is { } oldIds)
            {
                var changed=touched.Where(id=>rows.TryGetValue(id,out var row)&&matches(row));
                ids=oldIds.Where(id=>rows.ContainsKey(id)&&!touched.Contains(id)).Concat(changed);
            }
            else ids=rows.Values.Where(matches).Select(r=>CText(r,"id"));
            var members=ids.Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            JsonNode? representation=JsonSerializer.SerializeToNode(members);
            var bits=new byte[(orderedIds.Length+7)/8];foreach(var id in members){var i=positions[id];bits[i/8]|=(byte)(1<<(i%8));}
            var packed=JsonValue.Create("b1:"+Base64Url(bits));
            if(CanonicalNode(packed).Length<CanonicalNode(representation).Length)representation=packed;
            var value=CanonicalNode(representation);var cost=128L+Encoding.UTF8.GetByteCount(key)+Encoding.UTF8.GetByteCount(value);
            if(index.TryGetValue(key,out var priorValue))budget-=128L+Encoding.UTF8.GetByteCount(key)+Encoding.UTF8.GetByteCount(priorValue);
            Require(budget+cost<=MaxCarouselBytes&&(index.ContainsKey(key)||index.Count<MaxCarouselViews),"United carousel index capacity exceeded");
            index[key]=value;budget+=cost;return true;
        }
        // Precompute native library eligibility once. The existing card variant
        // guard and sort/shuffle semantics are still applied to these IDs.
        foreach(var lib in libraries)
        {
            var id=CText(lib,"id");if(legacy.Contains(id))continue;
            var collection=CText(lib,"category")=="collections";
            Add("library:"+id,r=>CStrings(r,"shelf_ids").Contains(id)&&(collection?CText(r,"type")=="BoxSet":Root(r)));
        }
        Add("library:collections",r=>CText(r,"type")=="BoxSet");
        // Saved genre keys have the exact client grammar, including AND/OR.
        var savedOrder=CStrings(rules,"genreOrder");
        var genreKeys=savedOrder.Where(k=>k.StartsWith("genre:",StringComparison.Ordinal)).ToList();
        string SingleGenre(string genre)=>UnitedCarouselText.SingleGenreKey(genre);
        if(savedOrder.Length==0)genreKeys.AddRange(CStrings(rules,"genres").Select(g=>SingleGenre(CGenre(g))));
        foreach(var key in genreKeys.Distinct(StringComparer.Ordinal))
        {
            try
            {
                using var parsed=JsonDocument.Parse(key[6..]);var a=parsed.RootElement;
                if(a.ValueKind!=JsonValueKind.Array||a.GetArrayLength()!=5||a[0].ValueKind!=JsonValueKind.Array||a[1].ValueKind is not (JsonValueKind.True or JsonValueKind.False)||a[2].ValueKind is not (JsonValueKind.True or JsonValueKind.False)||a[3].ValueKind!=JsonValueKind.Array||a[4].ValueKind!=JsonValueKind.Array)continue;
                var selected=a[0].EnumerateArray().Select(x=>x.GetString()!).ToArray();if(selected.Length==0||selected.Length>64)continue;
                var included=a[3].EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal);
                var excluded=a[4].EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal);
                if(!included.Concat(excluded).All(GuidN))continue;
                bool GenreMatch(JsonElement r)=>Candidate(r)&&(a[2].GetBoolean()?CStrings(r,"library_ids").Length==0||!CStrings(r,"library_ids").All(excluded.Contains):CStrings(r,"library_ids").Any(included.Contains))&&(a[1].GetBoolean()?selected.All(Genres(r).Contains):selected.Any(Genres(r).Contains));
                // The client canonicalizes single genres to its default preset.
                var canonicalKey=selected.Length==1&&a[2].GetBoolean()&&included.Count==0&&excluded.Count==0?SingleGenre(selected[0]):key;
                Add(canonicalKey,GenreMatch);
                var languages=CStrings(CGet(rules,"genreLanguages"),canonicalKey);
                if(languages.Length is >0 and <4)
                {
                    var oldLanguages=CStrings(CGet(priorRules,"genreLanguages"),canonicalKey);
                    Add("genre-lang:"+canonicalKey,r=>GenreMatch(r)&&languages.Any(language=>CTrack(r,language)),languages.SequenceEqual(oldLanguages,StringComparer.Ordinal));
                }
            }
            catch(Exception ex) when(ex is JsonException or InvalidOperationException){/* malformed legacy preference remains local */}
        }
        if(CGet(rules,"customCarousels").ValueKind==JsonValueKind.Array)foreach(var def in CGet(rules,"customCarousels").EnumerateArray())
        {
            var key=CText(def,"key");if(!key.StartsWith("custom:",StringComparison.Ordinal)||!GuidN(key[7..]))continue;
            var previousDef=CGet(priorRules,"customCarousels").ValueKind==JsonValueKind.Array?CGet(priorRules,"customCarousels").EnumerateArray().FirstOrDefault(d=>CText(d,"key")==key):default;
            var sameDefinition=SameCarouselPredicate(previousDef,def)&&(CText(def,"pending")!="yes"||SameField(prior,h,"pendingMal"));
            // Timed predicates can change without any row hash change.
            var timed=CTemporal(def);
            if(Add(key,r=>Candidate(r)&&CCustom(def,r,Anime(r),Genres(r),seasons.GetValueOrDefault(CText(r,"id"))??Array.Empty<JsonElement>(),pending,now),sameDefinition&&(!timed||!CarouselDue(previous?.HeaderJson??"{}",now))))
            {
                if(timed)foreach(var row in rows.Values.Where(Candidate))
                {var boundary=CNextBoundary(def,row,now);if(boundary.HasValue&&(nextCheck is null||boundary.Value<nextCheck.Value))nextCheck=boundary;}
            }
        }
        header["carouselIndexHash"]=CarouselManifest(index);if(nextCheck.HasValue)header["carouselNextCheck"]=nextCheck.Value;
        return (CanonicalNode(header),index);
    }

}
