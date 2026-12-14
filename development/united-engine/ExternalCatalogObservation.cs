using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal sealed record NfoContentEvidence(int Candidates,int Present,string Fingerprint);

// Candidate paths come only from the host's actual NFO selection. Keep raw
// paths in this short-lived observation; neither paths nor file bytes are
// persisted. This is not a proof of watcher coverage or all NFO dependencies.
internal sealed class NfoContentObservation(CancellationToken cancel)
{
    private readonly Dictionary<string,string?> _files=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
    private const int MaxCandidates=300000,MaxFileBytes=3000000;
    private readonly Dictionary<Guid,FolderNfoCheck> _folders=new();
    private static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private bool _sealed;
    private byte[]? Load(string path)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            using var stream=File.OpenRead(path);
            if(stream.Length>MaxFileBytes)throw new IOException("United NFO content budget exceeded");
            using var buffer=new MemoryStream((int)stream.Length);
            var block=new byte[65536];int count;
            while((count=stream.Read(block,0,block.Length))!=0)
            {
                cancel.ThrowIfCancellationRequested();
                if(buffer.Length+count>MaxFileBytes)throw new IOException("United NFO content budget exceeded");
                buffer.Write(block,0,count);
            }
            return buffer.ToArray();
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    private bool _verified;
    internal static string PathDigest(string path)
    {
        var key=Key(path);
        return Digest(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows()?key.ToUpperInvariant():key));
    }
    private static string Key(string path)
    {
        if(!Path.IsPathFullyQualified(path)||!Path.GetExtension(path).Equals(".nfo",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Invalid United NFO candidate");
        return Path.GetFullPath(path);
    }
    internal void Track(string path)
    {
        if(_sealed)throw new InvalidOperationException("United NFO observation sealed");
        path=Key(path);
        if(_files.ContainsKey(path))return;
        if(_files.Count>=MaxCandidates)throw new IOException("United NFO candidate budget exceeded");
        var data=Load(path);_files.Add(path,data is null?null:Digest(data));
    }
    internal byte[]? Read(string path)
    {
        path=Key(path);Track(path);
        var bytes=Load(path);
        if(_files[path]!=(bytes is null?null:Digest(bytes)))throw new IOException("United NFO content changed during read");
        return bytes;
    }
    // This is the actual classifier input, including a negative result.
    // These identities came from the authorized listing, not a path guess.
    internal string ClassifyFolder(Guid folder,string path)
    {
        if(folder==Guid.Empty||!Path.IsPathFullyQualified(path))throw new IOException("Invalid United folder classifier input");
        var tv=Path.Combine(path,"tvshow.nfo");var movie=Path.Combine(path,"movie.nfo");
        var tvExists=Read(tv) is not null;var movieExists=Read(movie) is not null;
        var check=new FolderNfoCheck(folder,PathDigest(tv),PathDigest(movie),tvExists?"Series":movieExists?"Movie":"");
        if(_folders.TryGetValue(folder,out var previous)&&previous!=check)throw new IOException("United folder classification changed");
        if(!_folders.ContainsKey(folder)&&_folders.Count>=MaxCandidates/2)throw new IOException("United folder classification budget exceeded");
        _folders[folder]=check;
        return check.Type;
    }
    internal NfoContentEvidence? Seal()
    {
        if(_sealed)return null;
        _sealed=true;
        foreach(var (path,expected) in _files)
        {
            var bytes=Load(path);
            if(expected!=(bytes is null?null:Digest(bytes)))return null;
        }
        _verified=true;
        return Evidence(VerifiedFiles(),VerifiedFolders());
    }
    // Raw paths are returned only to this administrative request for a
    // watcher audit and final content comparison; never serialize them.
    internal string[] VerifiedPaths()
    {
        if(!_verified)throw new InvalidOperationException("United NFO observation not verified");
        return _files.Keys.ToArray();
    }
    internal FolderNfoCheck[] VerifiedFolders()
    {
        if(!_verified)throw new InvalidOperationException("United NFO observation not verified");
        return _folders.Values.OrderBy(x=>x.Folder).ToArray();
    }
    internal NfoObservedFile[] VerifiedFiles()
    {
        if(!_verified)throw new InvalidOperationException("United NFO observation not verified");
        return _files.Select(x=>new NfoObservedFile(PathDigest(x.Key),x.Value)).OrderBy(x=>x.Key,StringComparer.Ordinal).ToArray();
    }
    internal bool RecheckFiles(IReadOnlyCollection<NfoObservedFile> expected,IReadOnlyCollection<string> paths)
        =>ReadFilesForRecheck(expected,paths) is not null;
    // Return the newly read digests rather than re-labeling the expected
    // values as evidence. Paths and file bytes never enter the receipt.
    internal NfoObservedFile[]? ReadFilesForRecheck(IReadOnlyCollection<NfoObservedFile> expected,IReadOnlyCollection<string> paths)
    {
        cancel.ThrowIfCancellationRequested();
        if(_sealed)throw new InvalidOperationException("United NFO recheck sealed");
        if(expected.Count>SharedExternalInventory.Limit||paths.Count>SharedExternalInventory.Limit)return null;
        var byKey=expected.ToDictionary(x=>x.Key,StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var observed=new List<NfoObservedFile>(expected.Count);
        foreach(var path in paths)
        {
            cancel.ThrowIfCancellationRequested();
            var key=PathDigest(path);
            if(!seen.Add(key))continue;
            if(!byKey.TryGetValue(key,out var file))return null;
            var bytes=Load(path);
            var actual=new NfoObservedFile(key,bytes is null?null:Digest(bytes));
            if(file!=actual)return null;
            observed.Add(actual);
        }
        return seen.Count==byKey.Count?observed.ToArray():null;
    }
    internal static NfoContentEvidence Evidence(IReadOnlyCollection<NfoObservedFile> files,IReadOnlyCollection<FolderNfoCheck>? folders=null)
    {
        if(files.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()!=files.Count)
            throw new InvalidDataException("Duplicate NFO observation key");
        var entries=files.Select(x=>new{key=x.Key,content=x.Content}).OrderBy(x=>x.key,StringComparer.Ordinal).ToArray();
        var checks=(folders??Array.Empty<FolderNfoCheck>()).OrderBy(x=>x.Folder).ToArray();
        if(checks.Length>MaxCandidates/2||checks.Select(x=>x.Folder).Distinct().Count()!=checks.Length)
            throw new InvalidDataException("Duplicate or excessive folder classification");
        var byKey=files.ToDictionary(x=>x.Key,StringComparer.Ordinal);
        foreach(var f in checks)
        {
            if(f.Folder==Guid.Empty||f.TvKey==f.MovieKey||
               !byKey.TryGetValue(f.TvKey,out var tv)||!byKey.TryGetValue(f.MovieKey,out var movie)||
               f.Type!=(tv.Content is not null?"Series":movie.Content is not null?"Movie":""))
                throw new InvalidDataException("Folder classification differs from observed NFO files");
        }
        // Keep the old digest for ordinary native-only observations. Any
        // folder evidence is bound into the same durable NFO receipt.
        var hash=checks.Length==0?Digest(JsonSerializer.SerializeToUtf8Bytes(entries)):
            Digest(JsonSerializer.SerializeToUtf8Bytes(new{version="mf-nfo-folder-v1",entries,checks}));
        return new(files.Count,files.Count(x=>x.Content is not null),hash);
    }
}

internal sealed record LanguageSourceRow(Guid Id,string? Pl,string? En,bool Partial,bool? OtherAudio,bool? OtherSubtitles);
internal sealed record LanguageContentEvidence(int Count,bool FilePresent,string Fingerprint);
internal static class LanguageContentObservation
{
    // Strictly compare the on-disk source with the in-memory generation used
    // by the producer. Absence, partial flags, and false flags are distinct.
    // This does not claim that every stream has already been indexed.
    internal static LanguageContentEvidence? Observe(string? disk,DateTimeOffset? updated,IEnumerable<LanguageSourceRow> memory,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        var rows=new Dictionary<Guid,LanguageSourceRow>();
        bool Mode(string? mode)=>mode is null or "audio" or "subtitles" or "both";
        foreach(var row in memory)
        {
            cancel.ThrowIfCancellationRequested();
            if(rows.Count>=1000000||row.Id==Guid.Empty||!Mode(row.Pl)||!Mode(row.En)||!rows.TryAdd(row.Id,row))return null;
        }
        if(disk is null)
        {
            if(rows.Count!=0||updated.HasValue)return null;
        }
        else try
        {
            using var doc=JsonDocument.Parse(disk);var root=doc.RootElement;
            bool Object(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&value.EnumerateObject().Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()==value.EnumerateObject().Count();
            if(!Object(root)||!root.TryGetProperty("Schema",out var schema)||schema.ValueKind!=JsonValueKind.Number||!schema.TryGetInt32(out int version)||version!=2||
               !root.TryGetProperty("UpdatedUtc",out var time)||!root.TryGetProperty("Items",out var items)||!Object(items))return null;
            DateTimeOffset? at=null;
            if(time.ValueKind!=JsonValueKind.Null)
            {
                if(time.ValueKind!=JsonValueKind.String||!time.TryGetDateTimeOffset(out var value))return null;
                at=value;
            }
            if(at!=updated)return null;
            string? Text(JsonElement row,string name)
            {
                if(!row.TryGetProperty(name,out var v)||v.ValueKind==JsonValueKind.Null)return null;
                if(v.ValueKind!=JsonValueKind.String)throw new JsonException();
                return v.GetString();
            }
            bool? Flag(JsonElement row,string name)
            {
                if(!row.TryGetProperty(name,out var v)||v.ValueKind==JsonValueKind.Null)return null;
                if(v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new JsonException();
                return v.GetBoolean();
            }
            var seen=new HashSet<Guid>();
            foreach(var entry in items.EnumerateObject())
            {
                cancel.ThrowIfCancellationRequested();
                var row=entry.Value;
                if(!Guid.TryParse(entry.Name,out var id)||!seen.Add(id)||!Object(row)||
                   !Guid.TryParse(Text(row,"id"),out var actual)||actual!=id||Flag(row,"partial") is not bool partial||
                   !rows.TryGetValue(id,out var expected))return null;
                var observed=new LanguageSourceRow(id,Text(row,"pl"),Text(row,"en"),partial,Flag(row,"other_audio"),Flag(row,"other_subtitles"));
                if(observed!=expected)return null;
            }
            if(seen.Count!=rows.Count)return null;
        }
        catch(JsonException){return null;}
        var fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{version="mf-language-content-v1",present=disk is not null,updated=updated?.UtcDateTime.Ticks,rows=rows.Values.OrderBy(x=>x.Id)}))).ToLowerInvariant();
        return new(rows.Count,disk is not null,fingerprint);
    }
}
internal sealed record ExternalCatalogEvidence(Scope Scope,NfoContentEvidence Nfo,LanguageContentEvidence Language,string Configuration);

 
// Checks the actual serialized projection, not merely the existence of an index.
// Unknown, partial and positively absent flags must not be conflated.
internal sealed record LanguageProjectionAudit(int Rows,int Indexed,int Unknown);
internal static class LanguageProjectionConsumption
{
    internal static LanguageProjectionAudit? Check(IReadOnlyCollection<JsonElement> rows,
        IReadOnlyDictionary<Guid,LanguageSourceRow> source,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        var seen=new HashSet<Guid>();int indexed=0,unknown=0;
        static bool Match(JsonElement obj,string name,object? expected)
        {
            if(!obj.TryGetProperty(name,out var actual))return false;
            return expected switch
            {
                null=>actual.ValueKind==JsonValueKind.Null,
                bool b=>actual.ValueKind==(b?JsonValueKind.True:JsonValueKind.False),
                string s=>actual.ValueKind==JsonValueKind.String&&actual.GetString()==s,
                _=>false
            };
        }
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("nativeType",out var type)||type.ValueKind!=JsonValueKind.String||
               !row.TryGetProperty("id",out var identity)||identity.ValueKind!=JsonValueKind.String||
               !Guid.TryParseExact(identity.GetString(),"N",out var id)||id==Guid.Empty||!seen.Add(id))return null;
            if(type.GetString() is not ("Movie" or "Series" or "Season"))
            {
                if(row.TryGetProperty("flags",out _))return null;
                continue;
            }
            var found=source.TryGetValue(id,out var entry);
            if(found&&(entry is null||entry.Id!=id))return null;
            if(found)indexed++;else unknown++;
            var flags=entry??new LanguageSourceRow(id,null,null,true,null,null);
            if(!row.TryGetProperty("flags",out var nested)||nested.ValueKind!=JsonValueKind.Object||
               !nested.TryGetProperty("id",out var flagId)||flagId.ValueKind!=JsonValueKind.String||
               !Guid.TryParse(flagId.GetString(),out var actualId)||actualId!=id||
               !Match(nested,"pl",flags.Pl)||!Match(nested,"en",flags.En)||!Match(nested,"partial",flags.Partial)||
               !Match(nested,"other_audio",flags.OtherAudio)||!Match(nested,"other_subtitles",flags.OtherSubtitles))return null;
            bool? Known(bool present)=>present?true:flags.Partial?null:false;
            bool? otherAudio=flags.En is "audio" or "both"?true:flags.OtherAudio??(!flags.Partial&&flags.Pl is not ("audio" or "both")?true:(bool?)null);
            bool? otherSubtitles=flags.En is "subtitles" or "both"?true:flags.OtherSubtitles;
            if(!Match(row,"pl_audio",Known(flags.Pl is "audio" or "both"))||
               !Match(row,"pl_subtitles",Known(flags.Pl is "subtitles" or "both"))||
               !Match(row,"en_subtitles",Known(flags.En is "subtitles" or "both"))||
               !Match(row,"other_audio",otherAudio)||!Match(row,"other_subtitles",otherSubtitles))return null;
        }
        return new(indexed+unknown,indexed,unknown);
    }
}


// Parsed values from the request-local strict NFO reader. No path, raw
// file bytes or user data are retained in the administrative diagnostics.
internal sealed record NfoProjectionFields(string OriginalTitle,string DisplayTitle,string Year,string Plot,
    string Kind,string[] Genres,int? MalId,int? SeasonNumber,int? AirYear,string AirSeason);
internal sealed record NfoProjectionAudit(int CatalogRows,int Cards,int Missing,int Present,int MalAirCandidates=0,int MalAirEnriched=0);
internal static class NfoProjectionConsumption
{
    internal static NfoProjectionAudit? Check(IReadOnlyCollection<JsonElement> rows,
        Func<Guid,string,(bool Observed,NfoProjectionFields? Fields)> lookup,CancellationToken cancel=default,
        IReadOnlyDictionary<int,string>? premieres=null)
    {
        int catalog=0,cards=0,missing=0,present=0,airCandidates=0,airEnriched=0;var seen=new HashSet<Guid>();
        static bool Match<T>(JsonElement obj,string name,T expected)=>
            obj.TryGetProperty(name,out var actual)&&actual.GetRawText()==JsonSerializer.SerializeToElement(expected).GetRawText();
        static bool Anime(JsonElement obj)=>obj.TryGetProperty("anime",out var a)&&a.ValueKind==JsonValueKind.True;
        static string? Text(JsonElement obj,string name)=>obj.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        bool CheckOne(JsonElement obj,Guid id,string type,bool card,bool folder)
        {
            var (observed,f)=lookup(id,type);
            if(!observed)return false; // absent NFO is valid; absent observation is not
            if(f is null)missing++;else present++;
            if(card)
            {
                cards++;
                var title=!string.IsNullOrWhiteSpace(f?.OriginalTitle)?f!.OriginalTitle:
                    folder?f?.DisplayTitle??"Brak tytułu w NFO":"Brak tytułu w NFO";
                return Match(obj,"title",title)&&Match(obj,"year",f?.Year??"")&&Match(obj,"format",f?.Kind??"")&&
                    Match(obj,"description",f?.Plot??"")&&Match(obj,"genres",f?.Genres??Array.Empty<string>())&&Match(obj,"malId",f?.MalId);
            }
            catalog++;
            var titles=f is null?Array.Empty<string>():new[]{f.OriginalTitle,f.DisplayTitle}
                .Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // Exact fallback from the same consumed MAL archive, including
            // absent and invalid dates. A missing NFO field is NOT permission
            // to accept an arbitrary value from the projection.
            var year=f?.AirYear;var season=f?.AirSeason??"";
            if(season.Length==0&&f?.MalId is int mid)
            {
                airCandidates++;
                if(premieres is not null&&premieres.TryGetValue(mid,out var raw))
                {
                    var date=raw.Trim();if(date.Length==7)date+="-01";
                    if(DateTime.TryParseExact(date,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None,out var premiere)&&(year is null||year==premiere.Year))
                    {
                        year??=premiere.Year;
                        season=premiere.Month switch{<=3=>"winter",<=6=>"spring",<=9=>"summer",_=>"autumn"};
                        airEnriched++;
                    }
                }
            }
            return Match(obj,"title",f?.OriginalTitle??"Brak tytułu w NFO")&&Match(obj,"search_titles",titles)&&
                Match(obj,"year",f?.Year??"")&&Match(obj,"plot",f?.Plot??"")&&Match(obj,"kind",f?.Kind??"")&&
                Match(obj,"genres",f?.Genres??Array.Empty<string>())&&Match(obj,"mal_id",f?.MalId)&&
                Match(obj,"season_number",type=="Season"?f?.SeasonNumber:null)&&
                Match(obj,"air_year",year)&&Match(obj,"air_season",season);
        }
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.ValueKind!=JsonValueKind.Object||!Guid.TryParseExact(Text(row,"id"),"N",out var id)||id==Guid.Empty||!seen.Add(id))return null;
            var type=Text(row,"type");var folder=Text(row,"nativeType")=="Folder";
            if(Anime(row)&&(type is not ("Movie" or "Series" or "Season")||!CheckOne(row,id,type,false,folder)))return null;
            bool Card(JsonElement card)=>!Anime(card)||(type is "Movie" or "Series")&&Text(card,"type")==type&&
                Text(card,"id")==id.ToString("N")&&CheckOne(card,id,type!,true,folder);
            if(row.TryGetProperty("card",out var card)&&!Card(card))return null;
            if(row.TryGetProperty("cardVariants",out var variants))
            {
                if(variants.ValueKind!=JsonValueKind.Object)return null;
                foreach(var variant in variants.EnumerateObject())if(!Card(variant.Value))return null;
            }
        }
        return new(catalog,cards,missing,present,airCandidates,airEnriched);
    }
}

// Audit the actual serialized v1 projection against its authorized native
// input DTO. This covers direct row/card fields, not the later history/MAL
// facts, collection membership graph or global shared source completeness.
// The per-profile proof connects the exact authorized DTO inputs to the
// unrestricted family read, and separately binds every stored common row.
// It is not proof of image bytes, native collection completeness or events.
internal sealed record SharedMetadataConsumptionAudit(int NativeRecords,int CommonRows,string NativeFingerprint,string CommonFingerprint,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ListingFingerprint=null);
internal sealed record SharedMetadataReplay(Scope Scope,IReadOnlyDictionary<Guid,string> Rows);
internal sealed record FinalSharedMetadataConsumption(Scope Scope,string Revision,SharedMetadataConsumptionAudit Audit);
internal static class SharedMetadataConsumption
{
    // Values common to an unrestricted BaseItem and its native DTO.
    // Normalize the timestamp to UTC and the native float rating to the
    // stored precision. Do not mix in user-dependent counts or UserData.
    internal static string Core(string type,string? name,string? overview,IEnumerable<string>? genres,string? year,
        string? created=null,long? runtime=null,double? rating=null)
    {
        long? utc=null;
        if(!string.IsNullOrEmpty(created))
        {
            if(!DateTimeOffset.TryParse(created,System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal|System.Globalization.DateTimeStyles.AdjustToUniversal,out var stamp))
                throw new InvalidDataException("United native metadata creation date invalid");
            if(stamp!=DateTimeOffset.MinValue)utc=stamp.UtcTicks;
        }
        return ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-native-descriptive-v2",type,name=name??"",overview=overview??"",
            genres=(genres??Array.Empty<string>()).Where(x=>!string.IsNullOrEmpty(x)).ToArray(),year=year??"",
            created=utc,runtime=runtime is >0?runtime:null,rating=rating is >0 and <=10?(float?)rating:null}));
    }
    internal static string Fingerprint(Scope scope,string kind,IReadOnlyDictionary<Guid,string> rows)
    {
        if(scope.Server==Guid.Empty||scope.IsShared||rows.Count>FullProjectionCodec.MaxRows||
           rows.Any(x=>x.Key==Guid.Empty||!SharedExternalInventory.Hash(x.Value)))
            throw new InvalidDataException("United shared metadata consumption identity invalid");
        return ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-shared-consumption-v1",server=scope.S,profile=scope.P,kind,
            rows=rows.OrderBy(x=>x.Key)}));
    }
    internal static void Verify(Scope scope,SharedMetadataConsumptionAudit audit,IReadOnlyCollection<Guid> authorized,
        IReadOnlyDictionary<Guid,string> global,IReadOnlyDictionary<Guid,string> common,SharedMetadataReplay? listing=null)
    {
        if(authorized.Count!=audit.NativeRecords||common.Count!=audit.CommonRows||authorized.Distinct().Count()!=authorized.Count||
           authorized.Any(id=>!common.ContainsKey(id)||!global.ContainsKey(id)))
            throw new InvalidDataException("United shared metadata coverage differs");
        var selected=authorized.ToDictionary(id=>id,id=>global[id]);
        if(Fingerprint(scope,"native",selected)!=audit.NativeFingerprint||
           Fingerprint(scope,"common",common)!=audit.CommonFingerprint)
            throw new InvalidDataException("United shared metadata content differs");
        if(listing is not null)
        {
            if(listing.Scope!=scope||listing.Rows.Count>FullProjectionCodec.MaxRows||
               audit.ListingFingerprint is null||!SharedExternalInventory.Hash(audit.ListingFingerprint)||
               common.Keys.Any(id=>!listing.Rows.ContainsKey(id))||
               Fingerprint(scope,"listing",common.Keys.ToDictionary(id=>id,id=>listing.Rows[id]))!=audit.ListingFingerprint)
                throw new InvalidDataException("United shared metadata listing differs");
        }
    }
}
internal sealed record NativeProjectionAudit(int Rows,int NativeMedia,int Folders,int Collections,int Cards,int NativeCards,int AnimeCards,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    SharedMetadataConsumptionAudit? Shared=null);
internal static class NativeProjectionConsumption
{
    private static JsonElement Field(JsonElement obj,string key)
        =>obj.ValueKind!=JsonValueKind.Object?default:obj.TryGetProperty(key,out var v)?v:
            obj.TryGetProperty(char.ToLowerInvariant(key[0])+key[1..],out v)?v:default;
    private static string Text(JsonElement obj,string key)=>Field(obj,key) is var v&&v.ValueKind is JsonValueKind.String or JsonValueKind.Number?v.ToString():"";
    private static double Number(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetDouble(out var n)?n:0;
    private static int? Count(JsonElement v,bool zero=false)=>v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>=(zero?0:1)?n:null;
    private static double? Rating(JsonElement v)=>Number(v) is >0 and <=10?Math.Round(Number(v),1):null;
    private static bool? Boolean(JsonElement v)=>v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():null;
    private static string[] Genres(JsonElement v)=>v.ValueKind==JsonValueKind.Array?v.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String)
        .Select(x=>x.GetString()??"").Where(x=>x.Length!=0).ToArray():Array.Empty<string>();
    private static bool Match<T>(JsonElement obj,string key,T expected)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var actual)&&
        JsonElement.DeepEquals(actual,JsonSerializer.SerializeToElement(expected));
    private static string Parent(JsonElement dto)
    {
        if(!Guid.TryParse(Text(dto,"SeriesId"),out var id)||id==Guid.Empty)
            if(!Guid.TryParse(Text(dto,"ParentId"),out id)||id==Guid.Empty)return "";
        return id.ToString("N");
    }
    // Exact common DTO inputs actually used by search/cards/facts. Child
    // counts and parent identity may depend on the authorized native query;
    // compare them to the SAME profile's independent full/targeted replay.
    // Image availability, not image bytes/tags, is what the projection uses.
    internal static string ListingFingerprint(JsonElement dto)
    {
        var type=Text(dto,"Type");
        return ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-consumed-native-listing-v1",
            type,title=Text(dto,"Name"),overview=Text(dto,"Overview"),genres=Genres(Field(dto,"Genres")),
            year=Text(dto,"ProductionYear"),created=Text(dto,"DateCreated"),
            rating=Rating(Field(dto,"CommunityRating")),runtime=Number(Field(dto,"RunTimeTicks")),
            primary=!string.IsNullOrWhiteSpace(Text(Field(dto,"ImageTags"),"Primary")),
            server=Text(dto,"ServerId"),parent=type=="Season"?Parent(dto):"",
            child=Count(Field(dto,"ChildCount")),recursive=Count(Field(dto,"RecursiveItemCount"))}));
    }
    internal static void ObserveListingMetadata(Dictionary<Guid,string> rows,JsonElement items,CancellationToken cancel)
    {
        foreach(var dto in items.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParse(Text(dto,"Id"),out var id)||id==Guid.Empty)
                throw new InvalidDataException("United shared metadata listing identity invalid");
            var hash=ListingFingerprint(dto);
            if(rows.TryGetValue(id,out var prior))
            {
                if(prior!=hash)throw new InvalidDataException("United shared metadata listing differs");
            }
            else
            {
                if(rows.Count>=FullProjectionCodec.MaxRows)throw new InvalidDataException("United shared metadata listing budget exceeded");
                rows.Add(id,hash);
            }
        }
    }
    internal static string GlobalCore(JsonElement dto)
        =>SharedMetadataConsumption.Core(Text(dto,"Type"),Text(dto,"Name"),Text(dto,"Overview"),Genres(Field(dto,"Genres")),
            Text(dto,"ProductionYear"),Text(dto,"DateCreated"),
            Field(dto,"RunTimeTicks").ValueKind==JsonValueKind.Number&&Field(dto,"RunTimeTicks").TryGetInt64(out var ticks)?ticks:null,
            Number(Field(dto,"CommunityRating")));
    private static string Watch(JsonElement dto)
    {
        var user=Field(dto,"UserData");if(user.ValueKind!=JsonValueKind.Object)return "unknown";
        if(Number(Field(user,"PlaybackPositionTicks"))>0)return "started";
        var total=Count(Field(dto,"RecursiveItemCount"))??(Text(dto,"Type")=="Season"?Count(Field(dto,"ChildCount")):null);
        var left=Field(user,"UnplayedItemCount");
        var percentage=Number(Field(user,"PlayedPercentage"));
        if(total.HasValue&&left.ValueKind==JsonValueKind.Number)
        {
            var n=Number(left);
            if(n>=0&&n<=total.Value)
                return n==0?"watched":n<total.Value||percentage is >0 and <100?"started":"unwatched";
        }
        if(Boolean(Field(user,"Played"))==true)return "watched";
        if(percentage is >0 and <100)return "started";
        return Boolean(Field(user,"Played"))==false||left.ValueKind==JsonValueKind.Number?"unwatched":"unknown";
    }
    internal static NativeProjectionAudit? Check(IReadOnlyCollection<JsonElement> rows,IReadOnlyDictionary<Guid,JsonElement> source,
        CancellationToken cancel=default,Scope? scope=null)
    {
        int media=0,folders=0,collections=0,cards=0,nativeCards=0,animeCards=0;var seen=new HashSet<Guid>();
        var nativeFields=new Dictionary<Guid,string>();var commonFields=new Dictionary<Guid,string>();var listingFields=new Dictionary<Guid,string>();
        if(rows.Count>FullProjectionCodec.MaxRows||source.Count>FullProjectionCodec.MaxRows)return null;
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.ValueKind!=JsonValueKind.Object||!Guid.TryParseExact(Text(row,"id"),"N",out var id)||id==Guid.Empty||
               !seen.Add(id)||!source.TryGetValue(id,out var dto)||!Guid.TryParse(Text(dto,"Id"),out var dtoId)||dtoId!=id)return null;
            var raw=Text(dto,"Type");var type=Text(row,"type");var anime=Boolean(Field(row,"anime"));
            if(anime is null||!Match(row,"nativeType",raw)||
               (raw=="Folder"?type is not ("Movie" or "Series"):type!=raw))return null;
            if(raw=="BoxSet"){if(anime.Value)return null;collections++;}
            else if(raw=="Folder")folders++;
            else if(raw is "Movie" or "Series" or "Season")media++;
            else return null;
            var genres=Genres(Field(dto,"Genres"));var title=Text(dto,"Name");var plot=Text(dto,"Overview");var year=Text(dto,"ProductionYear");
            var child=Count(Field(dto,"ChildCount"));var recursive=Count(Field(dto,"RecursiveItemCount"));
            var primary=!string.IsNullOrWhiteSpace(Text(Field(dto,"ImageTags"),"Primary"));var user=Field(dto,"UserData");
            var rating=Rating(Field(user,"Rating"));var watch=Watch(dto);var pos=Number(Field(user,"PlaybackPositionTicks"));var duration=Number(Field(dto,"RunTimeTicks"));
            if(!Match(row,"date_added",Text(dto,"DateCreated"))||!Match(row,"has_image",primary))return null;
            if(!anime.Value&&(!Match(row,"title",title)||!Match(row,"plot",plot)||!Match(row,"genres",genres)))return null;
            if(raw!="BoxSet")
            {
                int? episodes=anime.Value?recursive??(type=="Season"?child:null):type=="Series"?recursive:type=="Season"?child??recursive:null;
                if((!anime.Value&&(!Match(row,"year",year)||!Match(row,"kind",type=="Movie"?"Film":"Serial")))||
                   !Match(row,"parent_series_id",type=="Season"?Parent(dto):"")||!Match(row,"season_count",type=="Series"?child:null)||
                   !Match(row,"episode_count",episodes)||!Match(row,"community_rating",Rating(Field(dto,"CommunityRating")))||
                   !Match(row,"duration_minutes",duration>0?(double?)(duration/TimeSpan.TicksPerMinute):null)||
                   !Match(row,"progress_percent",duration<=0?0:Math.Round(Math.Clamp(100*pos/duration,0,100),1))||
                   !Match(row,"rating",rating)||!Match(row,"rating_known",user.ValueKind==JsonValueKind.Object)||
                   !Match(row,"favorite",Boolean(Field(user,"IsFavorite")))||!Match(row,"last_played",Text(user,"LastPlayedDate"))||
                   !Match(row,"remaining",Count(Field(user,"UnplayedItemCount"),true))||!Match(row,"watch_status",watch))return null;
            }
            bool Card(JsonElement card,bool? expectedAnime=null)
            {
                var a=Boolean(Field(card,"anime"));
                if(a is null||(expectedAnime.HasValue&&a!=expectedAnime)||raw=="BoxSet"&&a.Value||
                   !Match(card,"id",id.ToString("N"))||!Match(card,"type",type)||!Match(card,"serverId",Text(dto,"ServerId"))||
                   !Match(card,"hasPrimary",primary)||!Match(card,"seasons",type=="Series"?child:null)||
                   !Match(card,"episodes",type=="Series"?recursive:null)||!Match(card,"collectionCount",raw=="BoxSet"?child:null)||
                   !Match(card,"userRating",rating)||!Match(card,"positionTicks",Math.Max(0L,(long)pos))||!Match(card,"watchStatus",watch))return false;
                if(!a.Value&&(!Match(card,"title",title)||!Match(card,"year",year)||!Match(card,"description",plot)||
                   !Match(card,"format","")||!Match(card,"genres",genres)||!Match<int?>(card,"malId",null)))return false;
                cards++;if(a.Value)animeCards++;else nativeCards++;return true;
            }
            if(type is "Movie" or "Series" or "BoxSet")
            {
                if(!Card(Field(row,"card")))return null;
                if(row.TryGetProperty("cardVariants",out var variants))
                {
                    if(raw=="BoxSet"||variants.ValueKind!=JsonValueKind.Object)return null;
                    foreach(var v in variants.EnumerateObject())
                        if(v.Name is not ("anime" or "movies")||!Card(v.Value,v.Name=="anime"))return null;
                }
            }
            else if(row.TryGetProperty("card",out _)||row.TryGetProperty("cardVariants",out _))return null;
            if(scope.HasValue)
            {
                // The technical facts are copied from the verified search row
                // before private history/MAL transforms. They must not carry
                // unrelated common metadata with a self-consistent row hash.
                if(raw is "Movie" or "Series" or "Season")
                {
                    var facts=Field(row,"facts");
                    if(facts.ValueKind!=JsonValueKind.Object)return null;
                    foreach(var name in new[]{"id","type","title","year","parent_series_id","community_rating","duration_minutes"})
                        if(!row.TryGetProperty(name,out var expected)||!facts.TryGetProperty(name,out var actual)||
                           !JsonElement.DeepEquals(expected,actual))return null;
                    nativeFields.Add(id,GlobalCore(dto));
                }
                else if(row.TryGetProperty("facts",out _))return null;
                if(!anime.Value&&(!Match(row,"search_titles",Array.Empty<string>())||!Match<int?>(row,"air_year",null)||
                    !Match(row,"air_season","")||!Match<int?>(row,"season_number",null)||!Match<int?>(row,"mal_id",null)))return null;
                listingFields.Add(id,ListingFingerprint(dto));
                commonFields.Add(id,ProjectionRowCodec.Hash(ProjectionRowCodec.SplitRow(row.GetRawText()).Technical));
            }
        }
        SharedMetadataConsumptionAudit? shared=scope is { } owner?new(nativeFields.Count,commonFields.Count,
            SharedMetadataConsumption.Fingerprint(owner,"native",nativeFields),
            SharedMetadataConsumption.Fingerprint(owner,"common",commonFields),
            SharedMetadataConsumption.Fingerprint(owner,"listing",listingFields)):null;
        return new(rows.Count,media,folders,collections,cards,nativeCards,animeCards,shared);
    }
}

// Graph and badge consumption are distinct: a native collection may have
// children which aren't catalog media, and an authorized collection can be
// absent from the projection. Never substitute the projected degree for the
// actual authorized native count or silently treat an unresolved edge as full.
internal sealed record CollectionProjectionInput(IReadOnlyDictionary<Guid,(Guid Id,string Name)[]> Memberships,
    IReadOnlyDictionary<Guid,int> Counts);
internal sealed record CollectionProjectionAudit(int Roots,int Collections,int Edges,int UnprojectedEdges,int CountReads,int Badges,int ZeroCounts);
internal static class CollectionProjectionConsumption
{
    internal static CollectionProjectionAudit? Check(IEnumerable<JsonElement> rows,CollectionProjectionInput input,CancellationToken cancel=default)
    {
        var roots=new Dictionary<Guid,JsonElement>();var boxes=new Dictionary<Guid,JsonElement>();var seen=new HashSet<Guid>();
        static string Text(JsonElement obj,string name)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        static bool Match<T>(JsonElement obj,string key,T expected)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)&&JsonElement.DeepEquals(v,JsonSerializer.SerializeToElement(expected));
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(Text(row,"id"),"N",out var id)||id==Guid.Empty||!seen.Add(id)||seen.Count>FullProjectionCodec.MaxRows)return null;
            var type=Text(row,"type");
            if(type is "Movie" or "Series")roots.Add(id,row);
            else if(type=="BoxSet")boxes.Add(id,row);
            else if(type!="Season")return null;
        }
        if(!roots.Keys.ToHashSet().SetEquals(input.Memberships.Keys))return null;
        var reverse=boxes.Keys.ToDictionary(x=>x,x=>new List<string>());
        var selected=new HashSet<Guid>();int edges=0,outside=0,badges=0;
        foreach(var (id,row) in roots)
        {
            cancel.ThrowIfCancellationRequested();var memberships=input.Memberships[id];
            if(memberships is null||memberships.Any(x=>x.Id==Guid.Empty||x.Name is null)||
               memberships.Select(x=>x.Id).Distinct().Count()!=memberships.Length||memberships.Length>1000000-edges-outside)return null;
            var ordered=memberships.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id).ToArray();
            var allowed=memberships.Where(x=>boxes.ContainsKey(x.Id)).Select(x=>x.Id.ToString("N")).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            edges+=allowed.Length;outside+=memberships.Length-allowed.Length;
            if(!Match(row,"collection_ids",allowed))return null;
            foreach(var member in memberships)if(reverse.TryGetValue(member.Id,out var list))list.Add(id.ToString("N"));
            int? count=null;string? name=null;
            if(ordered.Length>0)
            {
                var chosen=ordered[0];selected.Add(chosen.Id);
                if(!input.Counts.TryGetValue(chosen.Id,out var n)||n<0)return null;
                if(n>0){count=n;name=chosen.Name;badges++;}
            }
            bool Card(JsonElement card)=>Match(card,"memberCollectionCount",count)&&Match(card,"memberCollectionName",name);
            if(!row.TryGetProperty("card",out var card)||!Card(card))return null;
            if(row.TryGetProperty("cardVariants",out var variants))
            {
                if(variants.ValueKind!=JsonValueKind.Object)return null;
                foreach(var variant in variants.EnumerateObject())if(!Card(variant.Value))return null;
            }
        }
        foreach(var (id,row) in boxes)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Match(row,"member_ids",reverse[id].OrderBy(x=>x,StringComparer.Ordinal).ToArray())||
               !row.TryGetProperty("card",out var card)||!Match<int?>(card,"memberCollectionCount",null)||
               !Match<string?>(card,"memberCollectionName",null))return null;
        }
        if(!selected.SetEquals(input.Counts.Keys))return null;
        return new(roots.Count,boxes.Count,edges,outside,selected.Count,badges,input.Counts.Count(x=>x.Value==0));
    }
}
