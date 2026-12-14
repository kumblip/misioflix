using Microsoft.Data.Sqlite;
using System.Text;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace MisioFlix.United.Development;

// Membership order is canonical ID order, not the final UI ranking.
// Do not expose an unauthenticated total or list of remaining members.
internal sealed record ProjectionViewPage(Scope Scope,string Revision,int MalAccount,string Key,int Offset,
    IReadOnlyList<ReadProjectionRow> Rows,int? NextOffset,bool ReconciliationPending)
{
    internal IReadOnlyDictionary<int,string>? MalFrames {get;init;}
    internal bool PreviewOnly {get;init;}
    // Internal authorization input only; cleared before returning to host.
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? AccessContext {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<ReadProjectionRow>? AccessRows {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<ReadProjectionRow>? AccessViewRows {get;init;}
}
// Trusted host adapter must verify the view itself (including empty pages),
// every returned row and sensitive reference, and the same request/account/
// policy through publication. No global or ID-only permission check.
internal sealed record ViewAuthorization(Scope Scope,
    Func<ProjectionViewPage,CancellationToken,Task<bool>> VerifyAsync,Func<bool> StillCurrent,bool RequireAccessContext=false,bool RequireAccessRelations=false,bool RequireWholeView=false,bool LatestPreview=false,string? RandomSeed=null,string? HistoryMode=null,bool IncludeMalFrames=false,bool AllowStagedPreview=false);

internal sealed partial class EngineStore
{
    internal const int ViewIdBlockSize=256;
    internal const int LatestPreviewLimit=25;
    internal const int RandomMemberLimit=50000;
    internal const string ViewReadDdl="""
CREATE TABLE IF NOT EXISTS united_view_latest(
 server TEXT NOT NULL, profile TEXT NOT NULL, view_key TEXT NOT NULL, revision TEXT NOT NULL,
 ids TEXT NOT NULL, receipt TEXT NOT NULL,
 PRIMARY KEY(server,profile,view_key),
 FOREIGN KEY(server,profile,view_key) REFERENCES profile_carousel_views(server,profile,view_key) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_view_history_rank(
 server TEXT NOT NULL, profile TEXT NOT NULL, view_key TEXT NOT NULL, mode TEXT NOT NULL, revision TEXT NOT NULL,
 ids TEXT NOT NULL, receipt TEXT NOT NULL, PRIMARY KEY(server,profile,view_key,mode),
 FOREIGN KEY(server,profile,view_key) REFERENCES profile_carousel_views(server,profile,view_key) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_view_read_state(
 server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL,
 manifest TEXT NOT NULL, universe TEXT NOT NULL, stamp_hash TEXT NOT NULL,
 PRIMARY KEY(server,profile), FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_view_read_hash(
 server TEXT NOT NULL, profile TEXT NOT NULL, view_key TEXT NOT NULL, receipt TEXT NOT NULL,
 PRIMARY KEY(server,profile,view_key),
 FOREIGN KEY(server,profile,view_key) REFERENCES profile_carousel_views(server,profile,view_key) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_view_id_block(
 server TEXT NOT NULL, profile TEXT NOT NULL, block_no INTEGER NOT NULL,
 ids TEXT NOT NULL, block_hash TEXT NOT NULL,
 PRIMARY KEY(server,profile,block_no), FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
""";
    private sealed record ViewReadStamp(string Revision,string Manifest,string Universe);
    private static string ViewStampHash(Scope scope,ViewReadStamp stamp)=>
        ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+JsonSerializer.Serialize(stamp));
    private static string ViewReceipt(Scope scope,string manifest,string key,string json)=>
        ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+manifest+"\n"+ViewDigest(key)+"\n"+ViewDigest(json));
    private static string BlockReceipt(Scope scope,string universe,int block,string ids)=>
        ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+universe+"\n"+block.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n"+ids);

    // Derived lookup index, sealed in the SAME transaction as rows/views.
    // No media payload or per-view member copy. One compact ordinal map
    // per profile, one digest per view. Reuses existing production encoding.
    // Deliberately validates the stored manifest and IDs at commit time;
    // this adds a bounded linear writer-side pass, never a request-side scan.
    private static void PutViewReadIndex(SqliteConnection db,SqliteTransaction tx,Scope scope,HeaderWriteResult header,RankDelta? delta=null)
    {
        using var doc=JsonDocument.Parse(header.FullHeader);
        var manifest=CText(doc.RootElement,"carouselIndexHash");
        var ids=StoredIds(db,tx,scope,CancellationToken.None);
        if(ids.Length!=header.Count||ids.Length>FullProjectionCodec.MaxRows)throw new InvalidDataException("View identity count mismatch");
        var universe=ProjectionRowCodec.Hash(string.Concat(ids));
        var views=new Dictionary<string,string>(StringComparer.Ordinal);long bytes=0;
        using(var c=Command(db,tx,"SELECT view_key,members_json FROM profile_carousel_views WHERE server=$s AND profile=$p ORDER BY view_key",Args(scope)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            var key=r.GetString(0);var json=r.GetString(1);
            bytes+=128L+Encoding.UTF8.GetByteCount(key)+Encoding.UTF8.GetByteCount(json);
            if(key.Length is 0 or >20064||bytes>StoredViewBytes||views.Count>=StoredViewLimit)
                throw new InvalidDataException("View index capacity");
            views.Add(key,json);
        }
        if(StoredViewManifest(views)!=manifest)throw new InvalidDataException("View index manifest mismatch");
        Run(db,tx,ViewReadDdl);
        // Validate the OLD state before replacing its revision and receipts.
        // Changes to the universe or ranking configuration are full fallback.
        ViewReadStamp? prior=null;
        if(delta is not null&&!delta.UniverseChanged&&SameHeaderField(delta.Previous,doc.RootElement,"libraries")&&
            SameHeaderField(delta.Previous,doc.RootElement,"carouselRules"))
        {
            using var c=Command(db,tx,"SELECT revision,manifest,universe,stamp_hash FROM united_view_read_state WHERE server=$s AND profile=$p",Args(scope));
            using var r=c.ExecuteReader();
            if(r.Read())
            {
                var old=new ViewReadStamp(r.GetString(0),r.GetString(1),r.GetString(2));
                if(old.Revision==delta.Revision&&old.Manifest==CText(delta.Previous,"carouselIndexHash")&&old.Universe==universe&&
                    ViewStampHash(scope,old)==r.GetString(3))prior=old;
            }
        }
        for(int start=0,block=0;start<ids.Length;start+=ViewIdBlockSize,block++)
        {
            var packed=string.Concat(ids.Skip(start).Take(ViewIdBlockSize));
            Run(db,tx,"INSERT INTO united_view_id_block(server,profile,block_no,ids,block_hash) VALUES($s,$p,$b,$ids,$hash) ON CONFLICT(server,profile,block_no) DO UPDATE SET ids=excluded.ids,block_hash=excluded.block_hash WHERE ids<>excluded.ids OR block_hash<>excluded.block_hash",
                Args(scope,("$b",block),("$ids",packed),("$hash",BlockReceipt(scope,universe,block,packed))));
        }
        Run(db,tx,"DELETE FROM united_view_id_block WHERE server=$s AND profile=$p AND block_no>=$n",Args(scope,("$n",(ids.Length+ViewIdBlockSize-1)/ViewIdBlockSize)));
        foreach(var (key,json) in views)
            Run(db,tx,"INSERT INTO united_view_read_hash(server,profile,view_key,receipt) VALUES($s,$p,$key,$hash) ON CONFLICT(server,profile,view_key) DO UPDATE SET receipt=excluded.receipt WHERE receipt<>excluded.receipt",
                Args(scope,("$key",key),("$hash",ViewReceipt(scope,manifest,key,json))));
        // FK cascades removed view receipts (full reconciliation too).
        var stamp=new ViewReadStamp(header.Revision,manifest,universe);
        Run(db,tx,"INSERT INTO united_view_read_state(server,profile,revision,manifest,universe,stamp_hash) VALUES($s,$p,$r,$m,$u,$hash) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,manifest=excluded.manifest,universe=excluded.universe,stamp_hash=excluded.stamp_hash",
            Args(scope,("$r",stamp.Revision),("$m",stamp.Manifest),("$u",stamp.Universe),("$hash",ViewStampHash(scope,stamp))));
        PutLatestPreviews(db,tx,scope,header,doc.RootElement,manifest,ids,views,prior,delta);
    }
    // Only IDs, no media or private fields copied. Use a single narrow
    // writer-side pass over committed row columns; no reconstruction of
    // full rows or relation graphs, and no catalog scan in the reader.
    // Unknown date formats disable this accelerator for the affected view.
    private sealed record LatestFact(string Type,string? Date,bool Card,bool Anime,bool Movies,
        string NativeType,string? Facts,string? History);
    private sealed record HistoryRankFact(string Id,long? Date,long? HistoryDate,double? Remaining,double? Rewatches,bool ValidFacts,bool ValidHistory);
    private static bool HistoryModeAllowed(string key,string mode)=>ProposalViewKey(key)&&
        (mode is "recent" or "finish"||key.StartsWith("custom:",StringComparison.Ordinal)&&mode is ("oldest-played" or "rewatches"));
    // Date.parse operates at millisecond precision. Only canonical ISO
    // dates with an explicit zone are accepted, not client-local dates.
    private static bool RankTime(JsonElement value,out long? date)
    {
        date=null;
        if(value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)return true;
        if(value.ValueKind!=JsonValueKind.String)return false;
        string s=value.GetString()!;
        if(s.Length==0)return true;
        if(s.Length>35||!System.Text.RegularExpressions.Regex.IsMatch(s,
            @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z")||
            !DateTimeOffset.TryParse(s,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var t))return false;
        date=t.ToUnixTimeMilliseconds();return true;
    }
    private static HistoryRankFact HistoryFact(string id,LatestFact f)
    {
        long? date=null,historyDate=null;double? remaining=null,rewatches=null;bool validFacts=false,validHistory=true;
        if(f.Facts is not null)
        {
            using var doc=JsonDocument.Parse(f.Facts);var fact=doc.RootElement;
            validFacts=fact.ValueKind==JsonValueKind.Object&&RankTime(CGet(fact,"last_played"),out date);
            var count=CGet(fact,"completed_count");
            if(count.ValueKind==JsonValueKind.Number&&count.TryGetDouble(out var n)&&double.IsFinite(n)&&n>=0)rewatches=Math.Max(0,n-1);
            else if(count.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))validFacts=false;
            var rem=CGet(fact,"remaining");
            if(rem.ValueKind==JsonValueKind.Number&&rem.TryGetDouble(out var r)&&double.IsFinite(r)&&r>0&&r==Math.Truncate(r))
            {if(f.Type=="Series"&&f.NativeType=="Series"&&CText(fact,"watch_status")=="started")remaining=r;}
            else if(rem.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)&&
                (rem.ValueKind!=JsonValueKind.Number||!rem.TryGetDouble(out var zero)||zero!=0))validFacts=false;
        }
        if(f.History is not null)
        {
            using var doc=JsonDocument.Parse(f.History);var h=doc.RootElement;
            validHistory=h.ValueKind==JsonValueKind.Object&&CText(h,"id")==id&&CText(h,"type")==f.Type&&RankTime(CGet(h,"lastPlayed"),out historyDate);
        }
        return new(id,date,historyDate,remaining,rewatches,validFacts,validHistory);
    }
    private static string HistoryReceipt(Scope scope,string revision,string key,string mode,string ids,string memberReceipt)
        =>LatestReceipt(scope,revision,key+"\n"+mode,ids,memberReceipt);
    private static void PutHistoryRank(SqliteConnection db,SqliteTransaction tx,Scope scope,HeaderWriteResult header,
        string key,string memberReceipt,string[] eligible,IReadOnlyDictionary<string,HistoryRankFact> facts)
    {
        bool custom=key.StartsWith("custom:",StringComparison.Ordinal);
        var all=eligible.Select(id=>facts[id]).ToArray();
        foreach(var mode in custom?new[]{"recent","finish","oldest-played","rewatches"}:new[]{"recent","finish"})
        {
            bool history=mode=="recent"&&!custom;
            if(history?all.Any(f=>!f.ValidHistory):all.Any(f=>!f.ValidFacts))continue;
            // Missing rewatch counts have a stable-input-order tie-break in
            // Home. Do not rank those until the full authorized pool exists.
            if(mode=="rewatches"&&all.Any(f=>f.Rewatches is null))continue;
            double? Value(HistoryRankFact f)=>mode switch
            {
                "finish"=>f.Remaining,"rewatches"=>f.Rewatches,
                _=>history?f.HistoryDate:f.Date
            };
            var selected=all.Where(f=>Value(f).HasValue);
            var ranked=(mode is "finish" or "oldest-played"?selected.OrderBy(Value):selected.OrderByDescending(Value))
                .ThenByDescending(f=>f.Date??0).ThenBy(f=>f.Id,StringComparer.Ordinal).Take(LatestPreviewLimit+1).ToArray();
            // Ordinary recent's secondary ordering comes from the history
            // name and source date string. Decline ties at the boundary too.
            if(history&&ranked.Select(f=>f.HistoryDate).Distinct().Count()!=ranked.Length)continue;
            var packed=string.Concat(ranked.Take(LatestPreviewLimit).Select(f=>f.Id));
            Run(db,tx,"INSERT INTO united_view_history_rank(server,profile,view_key,mode,revision,ids,receipt) VALUES($s,$p,$key,$mode,$r,$ids,$hash)",
                Args(scope,("$key",key),("$mode",mode),("$r",header.Revision),("$ids",packed),
                    ("$hash",HistoryReceipt(scope,header.Revision,key,mode,packed,memberReceipt))));
        }
    }
    private static Guid[]? ReadHistoryRank(SqliteConnection db,SqliteTransaction tx,Scope scope,ViewReadStamp stamp,string key,int limit,string mode)
    {
        using var c=Command(db,tx,"SELECT l.ids,l.receipt,h.receipt FROM united_view_history_rank l JOIN united_view_read_hash h ON h.server=l.server AND h.profile=l.profile AND h.view_key=l.view_key WHERE l.server=$s AND l.profile=$p AND l.view_key=$key AND l.mode=$mode AND l.revision=$r AND length(l.ids)<=$max",
            Args(scope,("$key",key),("$mode",mode),("$r",stamp.Revision),("$max",LatestPreviewLimit*32)));
        using var r=c.ExecuteReader();if(!r.Read())return null;
        var packed=r.GetString(0);
        if(packed.Length%32!=0||HistoryReceipt(scope,stamp.Revision,key,mode,packed,r.GetString(2))!=r.GetString(1))return null;
        var ids=Enumerable.Range(0,packed.Length/32).Select(i=>packed.Substring(i*32,32)).ToArray();
        if(ids.Any(id=>!GuidN(id))||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)return null;
        return ids.Take(limit).Select(id=>Guid.ParseExact(id,"N")).ToArray();
    }
    private static bool RankedDate(string value)
        =>value.Length==0||value.Length<=35&&System.Text.RegularExpressions.Regex.IsMatch(value,
            @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}(?:T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,9})?Z)?\z",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static string LatestReceipt(Scope scope,string revision,string key,string ids,string memberReceipt)
        =>ProjectionRowCodec.Hash(scope.S+"\n"+scope.P+"\n"+revision+"\n"+ViewDigest(key)+"\n"+memberReceipt+"\n"+ids);
    // Rebind a verified unchanged prefix, not its underlying members.
    // A corrupt prefix is recalculated, never silently blessed with a new hash.
    private static bool ReuseRanks(SqliteConnection db,SqliteTransaction tx,Scope scope,ViewReadStamp prior,
        HeaderWriteResult header,string manifest,string key,string json,HashSet<string> members)
    {
        var oldMember=ViewReceipt(scope,prior.Manifest,key,json);var newMember=ViewReceipt(scope,manifest,key,json);
        var saved=new List<(string? Mode,string Ids,string Hash)>();
        foreach(var history in new[]{false,true})
        {
            var sql=history?"SELECT mode,revision,ids,receipt FROM united_view_history_rank WHERE server=$s AND profile=$p AND view_key=$key":
                "SELECT NULL,revision,ids,receipt FROM united_view_latest WHERE server=$s AND profile=$p AND view_key=$key";
            using var c=Command(db,tx,sql,Args(scope,("$key",key)));using var r=c.ExecuteReader();
            while(r.Read())
            {
                var mode=r.IsDBNull(0)?null:r.GetString(0);var packed=r.GetString(2);
                if(r.GetString(1)!=prior.Revision||packed.Length>LatestPreviewLimit*32||packed.Length%32!=0||
                    mode is not null&&!HistoryModeAllowed(key,mode))return false;
                var ids=Enumerable.Range(0,packed.Length/32).Select(i=>packed.Substring(i*32,32)).ToArray();
                if(ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length||ids.Any(id=>!GuidN(id)||!members.Contains(id)))return false;
                var oldHash=mode is null?LatestReceipt(scope,prior.Revision,key,packed,oldMember):HistoryReceipt(scope,prior.Revision,key,mode,packed,oldMember);
                if(r.GetString(3)!=oldHash)return false;
                var hash=mode is null?LatestReceipt(scope,header.Revision,key,packed,newMember):HistoryReceipt(scope,header.Revision,key,mode,packed,newMember);
                saved.Add((mode,packed,hash));
            }
        }
        if(prior.Revision==header.Revision&&prior.Manifest==manifest)return true;
        foreach(var (mode,packed,hash) in saved)
        {
            var sql=mode is null?"UPDATE united_view_latest SET revision=$r,receipt=$hash WHERE server=$s AND profile=$p AND view_key=$key":
                "UPDATE united_view_history_rank SET revision=$r,receipt=$hash WHERE server=$s AND profile=$p AND view_key=$key AND mode=$mode";
            var args=Args(scope,("$key",key),("$r",header.Revision),("$hash",hash));
            if(mode is not null)args=[..args,("$mode",mode)];
            if(Run(db,tx,sql,args)!=1)throw new InvalidDataException("Missing reusable rank");
        }
        return true;
    }

    private static void PutLatestPreviews(SqliteConnection db,SqliteTransaction tx,Scope scope,HeaderWriteResult header,
        JsonElement full,string manifest,string[] ids,IReadOnlyDictionary<string,string> views,ViewReadStamp? prior,RankDelta? delta)
    {
        var facts=new Dictionary<string,LatestFact>(StringComparer.Ordinal);
        // Shared technical date/type; personal anime variant flags. This
        // matches card() and shelf() in united-views.js, including absent
        // card/variant and actual boolean (not numeric/string) anime flags.
        const string sql="""
SELECT p.item,json_extract(s.json,'$.type'),json_type(s.json,'$.date_added'),json_extract(s.json,'$.date_added'),
 json_type(p.personal_json,'$.card'),json_type(p.personal_json,'$.card.anime'),
 json_type(p.personal_json,'$.cardVariants.anime'),json_type(p.personal_json,'$.cardVariants.anime.anime'),
 json_type(p.personal_json,'$.cardVariants.movies'),json_type(p.personal_json,'$.cardVariants.movies.anime'),
 json_extract(s.json,'$.nativeType'),json_extract(p.personal_json,'$.facts'),json_extract(p.personal_json,'$.history')
 FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash
 WHERE p.server=$s AND p.profile=$p
""";
        var categories=new Dictionary<string,string>(StringComparer.Ordinal){{"library:collections","collections"}};
        foreach(var lib in CGet(full,"libraries").EnumerateArray())
            categories["library:"+CText(lib,"id")]=CText(lib,"category");
        // Proposals already have canonical, sealed membership. Their UI
        // latest sort has an input-order tie-break, unlike library shelves.
        // Do not accelerate ambiguous date ties or volatile predicates.
        var rules=CGet(full,"carouselRules");
        foreach(var key in views.Keys)
            if(key.StartsWith("genre:",StringComparison.Ordinal)||key.StartsWith("genre-lang:genre:",StringComparison.Ordinal))
                categories[key]="proposal";
        if(CGet(rules,"customCarousels").ValueKind==JsonValueKind.Array)
            foreach(var d in CGet(rules,"customCarousels").EnumerateArray())
            {
                var key=CText(d,"key");
                if(key.StartsWith("custom:",StringComparison.Ordinal)&&CText(d,"pending")!="yes"&&!CTemporal(d)&&!CTrue(d,"hidden"))
                    categories[key]="proposal";
            }
        // Decide affected views using verified membership and actual row
        // upserts, not just changed membership. A changed date/history can
        // alter rank without changing the set of members.
        var rebuild=new List<(string Key,string Category,string Json,string[] Members)>();
        var needed=new HashSet<string>(StringComparer.Ordinal);
        var known=ids.ToHashSet(StringComparer.Ordinal);
        if(prior is null)
        {
            Run(db,tx,"DELETE FROM united_view_latest WHERE server=$s AND profile=$p",Args(scope));
            Run(db,tx,"DELETE FROM united_view_history_rank WHERE server=$s AND profile=$p",Args(scope));
        }
        foreach(var (key,category) in categories)
        {
            if(!views.TryGetValue(key,out var json))continue;
            using var doc=JsonDocument.Parse(json);
            var members=CarouselMembers(doc.RootElement,ids);
            if(members is null||members.Distinct(StringComparer.Ordinal).Count()!=members.Length||
               members.Any(id=>!known.Contains(id)))throw new InvalidDataException("Invalid ranked membership");
            var set=members.ToHashSet(StringComparer.Ordinal);
            if(prior is not null&&!delta!.Views.Contains(key)&&!set.Overlaps(delta.Rows)&&
                ReuseRanks(db,tx,scope,prior,header,manifest,key,json,set))continue;
            if(prior is not null)
            {
                Run(db,tx,"DELETE FROM united_view_latest WHERE server=$s AND profile=$p AND view_key=$key",Args(scope,("$key",key)));
                Run(db,tx,"DELETE FROM united_view_history_rank WHERE server=$s AND profile=$p AND view_key=$key",Args(scope,("$key",key)));
            }
            rebuild.Add((key,category,json,members));needed.UnionWith(members);
        }
        // Read rank facts once per affected member. If the affected set is
        // the entire universe, use the old narrow scan; otherwise point
        // batches avoid touching unrelated private JSON.
        void LoadFacts(string query,(string,object)[] args)
        {
            using var c=Command(db,tx,query,args);
            using var r=c.ExecuteReader();while(r.Read())
            {
                string? T(int i)=>r.IsDBNull(i)?null:r.GetString(i);
                string? date=T(2) switch {null or "null"=>"","text"=>T(3),_=>null};
                if(date is not null&&!RankedDate(date))date=null;
                bool card=T(4)=="object";
                facts.Add(r.GetString(0),new(T(1)??"",date,card,
                    (T(6)=="object"?T(7):T(5))=="true",
                    (T(8)=="object"?T(9):T(5))=="false",T(10)??T(1)??"",T(11),T(12)));
            }
        }
        if(needed.Count>0&&needed.Count==ids.Length)LoadFacts(sql,Args(scope));
        else foreach(var batch in needed.Chunk(128))
        {
            var parameters=batch.Select((id,i)=>("$id"+i,(object)id)).ToArray();
            LoadFacts(sql+" AND p.item IN ("+string.Join(",",parameters.Select(x=>x.Item1))+")",[..Args(scope),..parameters]);
        }
        if(facts.Count!=needed.Count)throw new InvalidDataException("Rank row count mismatch");
        var historyFacts=facts.ToDictionary(x=>x.Key,x=>HistoryFact(x.Key,x.Value),StringComparer.Ordinal);
        foreach(var (key,category,json,members) in rebuild)
        {
            // Proposal membership already applies the same saved rules.
            // If a member cannot be represented, refuse rather than drop it.
            if(category=="proposal"&&members.Any(id=>!facts[id].Card||facts[id].Type is not ("Movie" or "Series")))continue;
            var eligible=members.Where(id=>{
                var f=facts[id];
                return f.Card&&(category=="proposal"?true:category=="collections"?f.Type=="BoxSet":
                    (f.Type is "Movie" or "Series")&&(category=="anime"?f.Anime:f.Movies));
            }).ToArray();
            if(category=="proposal")PutHistoryRank(db,tx,scope,header,key,ViewReceipt(scope,manifest,key,json),eligible,historyFacts);
            if(eligible.Any(id=>facts[id].Date is null))continue;
            var ordered=eligible.OrderByDescending(id=>facts[id].Date,StringComparer.Ordinal)
                .ThenBy(id=>id,StringComparer.Ordinal).Take(LatestPreviewLimit+1).ToArray();
            if(category=="proposal")
            {
                // Use the narrow YYYY-MM-DD or fixed whole-second UTC
                // formats only. Mixed formats/fractions may not follow JS
                // localeCompare exactly. Decline ties including the boundary.
                if(eligible.Any(id=>facts[id].Date is not {Length:10 or 20})||
                    eligible.Select(id=>facts[id].Date!.Length).Distinct().Count()>1||
                    ordered.Select(id=>facts[id].Date).Distinct(StringComparer.Ordinal).Count()!=ordered.Length)continue;
            }
            var packed=string.Concat(ordered.Take(LatestPreviewLimit));
            var receipt=LatestReceipt(scope,header.Revision,key,packed,ViewReceipt(scope,manifest,key,json));
            Run(db,tx,"INSERT INTO united_view_latest(server,profile,view_key,revision,ids,receipt) VALUES($s,$p,$key,$r,$ids,$hash)",
                Args(scope,("$key",key),("$r",header.Revision),("$ids",packed),("$hash",receipt)));
        }
    }
    private static Guid[]? ReadLatestPreview(SqliteConnection db,SqliteTransaction tx,Scope scope,ViewReadStamp stamp,string key,int limit)
    {
        using var c=Command(db,tx,"SELECT l.ids,l.receipt,h.receipt FROM united_view_latest l JOIN united_view_read_hash h ON h.server=l.server AND h.profile=l.profile AND h.view_key=l.view_key WHERE l.server=$s AND l.profile=$p AND l.view_key=$key AND l.revision=$r AND length(l.ids)<=$max",
            Args(scope,("$key",key),("$r",stamp.Revision),("$max",LatestPreviewLimit*32)));
        using var r=c.ExecuteReader();if(!r.Read())return null;
        var packed=r.GetString(0);
        if(packed.Length%32!=0||LatestReceipt(scope,stamp.Revision,key,packed,r.GetString(2))!=r.GetString(1))return null;
        var ids=Enumerable.Range(0,packed.Length/32).Select(i=>packed.Substring(i*32,32)).ToArray();
        if(ids.Any(id=>!GuidN(id))||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)return null;
        return ids.Take(limit).Select(id=>Guid.ParseExact(id,"N")).ToArray();
    }
    private static bool IsViewHash(string value)=>value.Length==64&&value.All(x=>x is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static ViewReadStamp? ReadViewStamp(SqliteConnection db,SqliteTransaction tx,Scope scope,SliceStamp slice)
    {
        using var c=Command(db,tx,"SELECT revision,manifest,universe,stamp_hash FROM united_view_read_state WHERE server=$s AND profile=$p",Args(scope));
        using var r=c.ExecuteReader();if(!r.Read())return null;
        var stamp=new ViewReadStamp(r.GetString(0),r.GetString(1),r.GetString(2));
        return stamp.Revision==slice.Anchor.Revision&&IsViewHash(stamp.Manifest)&&IsViewHash(stamp.Universe)&&
            ViewStampHash(scope,stamp)==r.GetString(3)?stamp:null;
    }

    private static Guid[] ReadViewIds(SqliteConnection db,SqliteTransaction tx,Scope scope,SliceStamp slice,
        ViewReadStamp stamp,string key,int offset,int limit,CancellationToken cancel)
    {
        string json,receipt;
        using(var c=Command(db,tx,"SELECT v.members_json,h.receipt FROM profile_carousel_views v JOIN united_view_read_hash h ON h.server=v.server AND h.profile=v.profile AND h.view_key=v.view_key WHERE v.server=$s AND v.profile=$p AND v.view_key=$key AND length(CAST(v.members_json AS BLOB))<=$max",
            Args(scope,("$key",key),("$max",FullProjectionCodec.MaxRows*35+2))))
        using(var r=c.ExecuteReader())
        {
            if(!r.Read())throw new InvalidDataException("Missing view");
            json=r.GetString(0);receipt=r.GetString(1);
        }
        if(ViewReceipt(scope,stamp.Manifest,key,json)!=receipt)throw new InvalidDataException("View checksum mismatch");
        using var doc=JsonDocument.Parse(json);var value=doc.RootElement;
        var output=new List<Guid>(limit);
        if(value.ValueKind==JsonValueKind.Array)
        {
            if(value.GetArrayLength()>slice.Anchor.Count)throw new InvalidDataException("View count mismatch");
            string? previous=null;int i=0;
            foreach(var member in value.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                if(member.ValueKind!=JsonValueKind.String||member.GetString() is not string id||!GuidN(id)||
                   previous is not null&&StringComparer.Ordinal.Compare(previous,id)>=0)
                    throw new InvalidDataException("Invalid explicit members");
                previous=id;
                if(i++>=offset&&output.Count<limit)output.Add(Guid.ParseExact(id,"N"));
            }
            return output.ToArray();
        }
        if(value.ValueKind!=JsonValueKind.String||value.GetString() is not string encoded||!encoded.StartsWith("b1:",StringComparison.Ordinal))
            throw new InvalidDataException("Unknown view encoding");
        encoded=encoded[3..];
        if(encoded.Any(c=>!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
            throw new InvalidDataException("Invalid bitset");
        var standard=encoded.Replace('-','+').Replace('_','/');
        var bits=Convert.FromBase64String(standard.PadRight((standard.Length+3)/4*4,'='));
        int count=slice.Anchor.Count;
        if(bits.Length!=(count+7)/8||Base64Url(bits)!=encoded||count%8!=0&&(bits[^1]>>(count%8))!=0)
            throw new InvalidDataException("Bitset universe mismatch");
        int seen=0,currentBlock=-1;string packed="";
        for(int ordinal=0;ordinal<count&&output.Count<limit;ordinal++)
        {
            cancel.ThrowIfCancellationRequested();
            if((bits[ordinal/8]&(1<<(ordinal%8)))==0||seen++<offset)continue;
            int block=ordinal/ViewIdBlockSize;
            if(block!=currentBlock)
            {
                using var c=Command(db,tx,"SELECT ids,block_hash FROM united_view_id_block WHERE server=$s AND profile=$p AND block_no=$b AND length(ids)<=$max",
                    Args(scope,("$b",block),("$max",ViewIdBlockSize*32)));
                using var r=c.ExecuteReader();
                if(!r.Read())throw new InvalidDataException("Missing ID block");
                packed=r.GetString(0);
                if(packed.Length!=Math.Min(ViewIdBlockSize,count-block*ViewIdBlockSize)*32||
                   BlockReceipt(scope,stamp.Universe,block,packed)!=r.GetString(1))throw new InvalidDataException("Invalid ID block");
                currentBlock=block;
            }
            var id=packed.Substring((ordinal%ViewIdBlockSize)*32,32);
            if(!GuidN(id))throw new InvalidDataException("Invalid ordinal identity");
            output.Add(Guid.ParseExact(id,"N"));
        }
        if(output.Distinct().Count()!=output.Count)throw new InvalidDataException("Duplicate ordinal identity");
        return output.ToArray();
    }

    // Random order is a per-request seeded permutation, independent of
    // canonical membership order and residual filters. Only compact IDs
    // are traversed; no full row, private payload or MAL archive is read
    // for the discarded members. Bounded even for a sparse huge universe.
    internal static string RandomRank(string seed,Guid id)=>ProjectionRowCodec.Hash(seed+":"+id.ToString("N"));
    // SHA-256's unsigned big-endian words compare exactly like the old
    // lowercase hex string. Keep only the best K ranks in a max heap;
    // no per-member hash strings and no whole-membership sort buffer.
    private readonly record struct RandomRankKey(ulong A,ulong B,ulong C,ulong D,Guid Id):IComparable<RandomRankKey>
    {
        public int CompareTo(RandomRankKey other)
        {
            int c=A.CompareTo(other.A);if(c!=0)return c;
            c=B.CompareTo(other.B);if(c!=0)return c;
            c=C.CompareTo(other.C);if(c!=0)return c;
            c=D.CompareTo(other.D);if(c!=0)return c;
            return string.CompareOrdinal(Id.ToString("N"),other.Id.ToString("N"));
        }
    }
    internal static Guid[] SelectRandomPrefix(IEnumerable<Guid> ids,string seed,int limit,CancellationToken cancel)
    {
        if(!GuidN(seed)||limit<1||limit>LatestPreviewLimit)throw new ArgumentException("Invalid random prefix");
        var best=new PriorityQueue<Guid,RandomRankKey>(limit,Comparer<RandomRankKey>.Create((a,b)=>b.CompareTo(a)));
        Span<byte> input=stackalloc byte[65];Span<byte> digest=stackalloc byte[32];Span<char> idText=stackalloc char[32];
        Encoding.ASCII.GetBytes(seed.AsSpan(),input);input[32]=(byte)':';
        foreach(var id in ids)
        {
            cancel.ThrowIfCancellationRequested();
            if(!id.TryFormat(idText,out int written,"N")||written!=32)throw new InvalidDataException("Invalid random identity");
            for(int i=0;i<32;i++)input[33+i]=(byte)idText[i];
            SHA256.HashData(input,digest);
            var rank=new RandomRankKey(BinaryPrimitives.ReadUInt64BigEndian(digest),BinaryPrimitives.ReadUInt64BigEndian(digest[8..]),
                BinaryPrimitives.ReadUInt64BigEndian(digest[16..]),BinaryPrimitives.ReadUInt64BigEndian(digest[24..]),id);
            if(best.Count<limit)best.Enqueue(id,rank);
            else if(best.TryPeek(out _,out var worst)&&rank.CompareTo(worst)<0)best.EnqueueDequeue(id,rank);
        }
        var result=new Guid[best.Count];
        for(int i=result.Length-1;i>=0;i--)result[i]=best.Dequeue();
        return result;
    }
    private static Guid[]? ReadRandomPreview(SqliteConnection db,SqliteTransaction tx,Scope scope,SliceStamp slice,
        ViewReadStamp stamp,string key,int limit,string seed,CancellationToken cancel)
    {
        var ids=ReadViewIds(db,tx,scope,slice,stamp,key,0,RandomMemberLimit+1,cancel);
        if(ids.Length>RandomMemberLimit)return null;
        return SelectRandomPrefix(ids,seed,limit,cancel);
    }
    // Rank only the requested shelf using the ordinary membership index.
    private static Guid[]? ReadUnsealedLibraryPreview(SqliteConnection db,SqliteTransaction tx,Scope scope,string key,int limit,string context,CancellationToken cancel)
    {
        using var doc=JsonDocument.Parse(context);
        var header=doc.RootElement;
        if(!HeaderScope(header,scope)||CGet(header,"libraries").ValueKind!=JsonValueKind.Array||
           CGet(header,"legacyLibraries").ValueKind!=JsonValueKind.Array)return null;
        var lib=key[8..];
        if(CGet(header,"legacyLibraries").EnumerateArray().Any(x=>x.GetString()==lib))return null;
        var matches=CGet(header,"libraries").EnumerateArray().Where(x=>CText(x,"id")==lib).ToArray();
        if(matches.Length!=1)return null;
        var category=CText(matches[0],"category");
        if(category is not ("anime" or "movies" or "series" or "mixed" or "collections"))return null;
        const string sql="""
SELECT p.item,json_type(s.json,'$.date_added'),json_extract(s.json,'$.date_added')
 FROM profile_relations r JOIN profile_items p
 ON p.server=r.server AND p.profile=r.profile AND p.item=r.item
 JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash
 WHERE r.server=$s AND r.profile=$p AND r.kind='shelf_ids' AND r.target=$lib
 AND json_type(p.personal_json,'$.card')='object'
 AND (($category='collections' AND json_extract(s.json,'$.type')='BoxSet')
 OR ($category<>'collections' AND json_extract(s.json,'$.type') IN ('Movie','Series')
 AND CASE WHEN $category='anime' THEN
 CASE WHEN json_type(p.personal_json,'$.cardVariants.anime')='object' THEN json_type(p.personal_json,'$.cardVariants.anime.anime') ELSE json_type(p.personal_json,'$.card.anime') END='true'
 ELSE CASE WHEN json_type(p.personal_json,'$.cardVariants.movies')='object' THEN json_type(p.personal_json,'$.cardVariants.movies.anime') ELSE json_type(p.personal_json,'$.card.anime') END='false' END))
 ORDER BY COALESCE(json_extract(s.json,'$.date_added'),'') COLLATE BINARY DESC,p.item COLLATE BINARY LIMIT $limit
""";
        using var c=Command(db,tx,sql,Args(scope,("$lib",lib),("$category",category),("$limit",limit)));
        using var r=c.ExecuteReader();var ids=new List<Guid>(limit);var seen=new HashSet<Guid>();
        while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            string? type=r.IsDBNull(1)?null:r.GetString(1);
            if(type is not (null or "null" or "text")||type=="text"&&!RankedDate(r.GetString(2))||
               !GuidN(r.GetString(0)))return null;
            var id=Guid.ParseExact(r.GetString(0),"N");if(!seen.Add(id))return null;ids.Add(id);
        }
        return ids.ToArray();
    }
    // The ordinary cache already stores per-profile carousel memberships
    // (compact arrays or bitsets). Rank the requested membership on demand;
    // never prepare or copy the entire media catalogue for a first page.
    private static Guid[]? ReadUnsealedProposalPreview(SqliteConnection db,SqliteTransaction tx,Scope scope,
        SliceStamp slice,string key,int limit,string context,string? seed,string? mode,CancellationToken cancel)
    {
        using var header=JsonDocument.Parse(context);var h=header.RootElement;
        var rules=CGet(h,"carouselRules");var libraries=CGet(h,"libraries");
        if(!HeaderScope(h,scope)||libraries.ValueKind!=JsonValueKind.Array||
            !StartupAccessInput.ConfiguredView(key,rules,libraries.EnumerateArray().Select(x=>CText(x,"id"))))return null;
        if(key.StartsWith("custom:",StringComparison.Ordinal))
        {
            var def=CGet(rules,"customCarousels").EnumerateArray().Single(x=>CText(x,"key")==key);
            if(CText(def,"pending")=="yes"||CTemporal(def)||CTrue(def,"hidden"))return null;
        }
        string json;
        using(var c=Command(db,tx,"SELECT members_json FROM profile_carousel_views WHERE server=$s AND profile=$p AND view_key=$key AND length(CAST(members_json AS BLOB))<=$max",
            Args(scope,("$key",key),("$max",FullProjectionCodec.MaxRows*35+2))))
        {
            if(c.ExecuteScalar() is not string value)return null;json=value;
        }
        using var doc=JsonDocument.Parse(json);
        var universe=doc.RootElement.ValueKind==JsonValueKind.String?StoredIds(db,tx,scope,cancel):Array.Empty<string>();
        if(doc.RootElement.ValueKind==JsonValueKind.String&&universe.Length!=slice.Anchor.Count)return null;
        var members=CarouselMembers(doc.RootElement,universe);
        if(members is null||members.Length>RandomMemberLimit||members.Length>slice.Anchor.Count||
           members.Any(id=>!GuidN(id))||members.Distinct(StringComparer.Ordinal).Count()!=members.Length)return null;
        if(seed is not null)
            return SelectRandomPrefix(members.Select(id=>Guid.ParseExact(id,"N")),seed,limit,cancel);
        // Only rank facts for members of this shelf, not entire JSON rows.
        // json_each avoids one query per ID and SQLite's variable limit.
        const string sql="""
SELECT p.item,json_extract(s.json,'$.type'),json_type(s.json,'$.date_added'),json_extract(s.json,'$.date_added'),
 json_type(p.personal_json,'$.card'),json_extract(s.json,'$.nativeType'),
 CASE WHEN $history=1 THEN json_extract(p.personal_json,'$.facts') END,
 CASE WHEN $history=1 THEN json_extract(p.personal_json,'$.history') END
 FROM json_each($members) m JOIN profile_items p
 ON p.server=$s AND p.profile=$p AND p.item=m.value
 JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash
""";
        var dates=new List<(string Id,string Date)>();
        var facts=new List<HistoryRankFact>();
        using(var c=Command(db,tx,sql,Args(scope,("$members",JsonSerializer.Serialize(members)),("$history",mode is null?0:1))))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            string? T(int i)=>r.IsDBNull(i)?null:r.GetString(i);
            var id=r.GetString(0);var type=T(1);
            if(type is not ("Movie" or "Series")||T(4)!="object")return null;
            if(mode is not null)facts.Add(HistoryFact(id,new(type,"",true,false,false,T(5)??type,T(6),T(7))));
            else
            {
                var date=T(3);
                if(T(2)!="text"||date is not {Length:10 or 20}||!RankedDate(date))return null;
                dates.Add((id,date));
            }
        }
        if(mode is null)
        {
            if(dates.Count!=members.Length||dates.Select(x=>x.Date.Length).Distinct().Count()>1)return null;
            var ordered=dates.OrderByDescending(x=>x.Date,StringComparer.Ordinal).ThenBy(x=>x.Id,StringComparer.Ordinal).Take(limit+1).ToArray();
            if(ordered.Select(x=>x.Date).Distinct(StringComparer.Ordinal).Count()!=ordered.Length)return null;
            return ordered.Take(limit).Select(x=>Guid.ParseExact(x.Id,"N")).ToArray();
        }
        bool history=mode=="recent"&&!key.StartsWith("custom:",StringComparison.Ordinal);
        if(facts.Count!=members.Length||(history?facts.Any(f=>!f.ValidHistory):facts.Any(f=>!f.ValidFacts))||
            mode=="rewatches"&&facts.Any(f=>f.Rewatches is null))return null;
        double? Value(HistoryRankFact f)=>mode switch{"finish"=>f.Remaining,"rewatches"=>f.Rewatches,_=>history?f.HistoryDate:f.Date};
        var selected=facts.Where(f=>Value(f).HasValue);
        var ranked=(mode is "finish" or "oldest-played"?selected.OrderBy(Value):selected.OrderByDescending(Value))
            .ThenByDescending(f=>f.Date??0).ThenBy(f=>f.Id,StringComparer.Ordinal).Take(limit+1).ToArray();
        if(history&&ranked.Select(f=>f.HistoryDate).Distinct().Count()!=ranked.Length)return null;
        return ranked.Take(limit).Select(f=>Guid.ParseExact(f.Id,"N")).ToArray();
    }

    private static bool ProposalViewKey(string key)=>key.StartsWith("genre:",StringComparison.Ordinal)||
        key.StartsWith("genre-lang:genre:",StringComparison.Ordinal)||key.StartsWith("custom:",StringComparison.Ordinal);

    internal async Task<ProjectionViewPage?> ReadAuthorizedViewPageAsync(ViewAuthorization authorization,string key,
        int offset,int limit,string? expectedRevision,Func<DateTimeOffset> clock,CancellationToken cancel=default)
    {
        ArgumentNullException.ThrowIfNull(authorization);ArgumentNullException.ThrowIfNull(clock);
        cancel.ThrowIfCancellationRequested();var scope=authorization.Scope;Validate(scope);
        bool random=authorization.RandomSeed is not null,history=authorization.HistoryMode is not null,ranked=authorization.LatestPreview||random||history;
        if(scope.IsShared||string.IsNullOrEmpty(key)||key.Length>20064||offset<0||
           offset>FullProjectionCodec.MaxRows||limit is <1 or >SliceRowLimit||
           offset>0&&expectedRevision is null||
           ranked&&(authorization.RequireWholeView||offset!=0||limit>LatestPreviewLimit||
               expectedRevision is null||!(key.StartsWith("library:",StringComparison.Ordinal)||ProposalViewKey(key)))||
           random&&(authorization.LatestPreview||history||!ProposalViewKey(key)||!GuidN(authorization.RandomSeed!))||
           history&&(authorization.LatestPreview||!HistoryModeAllowed(key,authorization.HistoryMode!)))return null;
        // A bounded preview uses the normal cache, never a full publication.
        // Saved proposal memberships can be ranked without checkpoint proof.
        bool allowPreview=authorization.AllowStagedPreview&&ranked&&
            !authorization.RequireWholeView&&!authorization.IncludeMalFrames&&
            (ProposalViewKey(key)||authorization.LatestPreview&&key.StartsWith("library:",StringComparison.Ordinal)&&GuidN(key[8..]));
        try
        {
            if(!authorization.StillCurrent())return null;
            var at=clock();SliceStamp slice;ViewReadStamp view=null!;ProjectionViewPage candidate;string? contextHash=null,previewContext=null;Guid[]? wholeIds=null,rankedIds=null;
            using(var db=OpenSliceRead())
            using(var tx=db.BeginTransaction(deferred:true))
            {
                var captured=ReadVisibleStamp(db,tx,scope,allowPreview);
                if(captured is null||expectedRevision is not null&&expectedRevision!=captured.Anchor.Revision)return null;
                slice=captured;
                if(slice.PreviewOnly)
                {
                    var context=ReadStartupPayload(db,tx,scope,slice.Anchor.Revision);
                    if(context is null)return null;
                    previewContext=context.Value.Payload;contextHash=context.Value.Hash;
                }
                else
                {
                    var indexed=ReadViewStamp(db,tx,scope,slice);if(indexed is null)return null;view=indexed;
                }
                IReadOnlyList<ReadProjectionRow>? wholeRows=null;
                IReadOnlyList<ReadProjectionRow>? rows;
                int? next;
                if(ranked)
                {
                    if(SlicePending(slice,at)&&!slice.PreviewOnly)return null;
                    rankedIds=slice.PreviewOnly?(ProposalViewKey(key)?
                        ReadUnsealedProposalPreview(db,tx,scope,slice,key,limit,previewContext!,authorization.RandomSeed,authorization.HistoryMode,cancel):
                        ReadUnsealedLibraryPreview(db,tx,scope,key,limit,previewContext!,cancel)):
                        random?ReadRandomPreview(db,tx,scope,slice,view,key,limit,authorization.RandomSeed!,cancel):
                        history?ReadHistoryRank(db,tx,scope,view,key,limit,authorization.HistoryMode!):ReadLatestPreview(db,tx,scope,view,key,limit);
                    if(rankedIds is null)return null;
                    rows=ReadSliceRows(db,tx,scope,rankedIds,cancel);if(rows is null)return null;
                    next=null; // no total, no pagination for this preview
                }
                else if(authorization.RequireWholeView)
                {
                    // One extra ID detects overflow without loading all media.
                    wholeIds=ReadViewIds(db,tx,scope,slice,view,key,0,SliceRowLimit+1,cancel);
                    if(wholeIds.Length>SliceRowLimit||offset>wholeIds.Length)return null;
                    wholeRows=ReadSliceRows(db,tx,scope,wholeIds,cancel);if(wholeRows is null)return null;
                    rows=wholeRows.Skip(offset).Take(limit).ToArray();
                    next=offset+rows.Count<wholeRows.Count?offset+rows.Count:null;
                }
                else
                {
                    var ids=ReadViewIds(db,tx,scope,slice,view,key,offset,limit,cancel);
                    rows=ReadSliceRows(db,tx,scope,ids,cancel);if(rows is null)return null;
                    next=rows.Count==limit?offset+rows.Count:null;
                }
                candidate=new(scope,slice.Anchor.Revision,slice.Anchor.MalAccount,key,offset,rows,next,SlicePending(slice,at))
                    {AccessViewRows=wholeRows,PreviewOnly=slice.PreviewOnly};
                if(authorization.IncludeMalFrames)
                {
                    if(SlicePending(slice,at)||ReadMalFrames(db,tx,scope,slice,rows) is not { } frames)return null;
                    candidate=candidate with {MalFrames=frames};
                }
                if(authorization.RequireAccessContext)
                {
                    if(slice.PreviewOnly)candidate=candidate with {AccessContext=previewContext};
                    else
                    {
                        var context=ReadStartupPayload(db,tx,scope,slice.Anchor.Revision);
                        if(context is null)return null;
                        contextHash=context.Value.Hash;
                        candidate=candidate with {AccessContext=context.Value.Payload};
                    }
                }
                if(authorization.RequireAccessRelations)
                {
                    var closure=ReadAccessClosure(db,tx,scope,wholeRows??rows,cancel);
                    if(closure is null)return null;
                    candidate=candidate with {AccessRows=closure};
                }
            }
            // Even a known empty page is authorized; missing is not empty.
            if(!await authorization.VerifyAsync(candidate,cancel).ConfigureAwait(false))return null;
            cancel.ThrowIfCancellationRequested();
            using(var db=OpenSliceRead())
            using(var tx=db.BeginTransaction(deferred:true))
                if(ReadVisibleStamp(db,tx,scope,allowPreview)!=slice||!slice.PreviewOnly&&ReadViewStamp(db,tx,scope,slice)!=view||
                    (authorization.RequireAccessContext||slice.PreviewOnly)&&ReadStartupPayload(db,tx,scope,slice.Anchor.Revision)?.Hash!=contextHash||
                    slice.PreviewOnly&&!authorization.RequireAccessRelations&&!AccessClosureCurrent(db,tx,scope,candidate.Rows,cancel)||
                    authorization.RequireAccessRelations&&!AccessClosureCurrent(db,tx,scope,candidate.AccessRows,cancel)||
                    authorization.IncludeMalFrames&&(!MalFramesCurrent(db,tx,scope,slice,candidate.Rows,candidate.MalFrames)||
                        !AccessClosureCurrent(db,tx,scope,candidate.Rows,cancel))||
                    ranked&&!slice.PreviewOnly&&((random?ReadRandomPreview(db,tx,scope,slice,view,key,limit,authorization.RandomSeed!,cancel):
                        history?ReadHistoryRank(db,tx,scope,view,key,limit,authorization.HistoryMode!):ReadLatestPreview(db,tx,scope,view,key,limit)) is not { } latestIds||
                        !latestIds.SequenceEqual(rankedIds!)||!AccessClosureCurrent(db,tx,scope,candidate.Rows,cancel))||
                    authorization.RequireWholeView&&(!ReadViewIds(db,tx,scope,slice,view,key,0,SliceRowLimit+1,cancel).SequenceEqual(wholeIds!)||
                    !AccessClosureCurrent(db,tx,scope,candidate.AccessViewRows,cancel)))return null;
            var latest=clock();if(latest<at||!authorization.StillCurrent()||(ranked||authorization.IncludeMalFrames)&&SlicePending(slice,latest)&&!slice.PreviewOnly)return null;
            cancel.ThrowIfCancellationRequested();
            return candidate with {AccessContext=null,AccessRows=null,AccessViewRows=null,ReconciliationPending=SlicePending(slice,latest)};
        }
        catch(Exception ex) when(ex is SqliteException or IOException or UnauthorizedAccessException or
            System.Net.Http.HttpRequestException or JsonException or InvalidDataException or ArgumentException or
            InvalidOperationException or PlanCoverageException or FormatException)
        {cancel.ThrowIfCancellationRequested();return null;}
    }
}
