using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

// These are preparation receipts, not Domain checkpoints. A private profile
// traversal cannot establish a server-wide source snapshot or dependency
// coverage. No conversion to FullSourceObservation is provided here.
internal sealed record ProducerSourceObservation(Scope Scope,NativeListingEvidence Listing,NativeFamilyEvidence Family,
    NativeResumeEvidence Resume,ExternalCatalogEvidence External,string Policy,PrivateProjectionInput? Private=null,
    ProjectionConsumptionCoverage? Projection=null,ResumeHistoryProof? ResumeHistory=null);

// These checks are tied to the exact durable revision, alongside the owned
// source audits. They are evidence of tested fields, NOT a domain checkpoint.
internal sealed record ResumeOutputAudit(int SourceRows,int VisibleRows,int HiddenRows,int ExcludedRows,string Fingerprint);
internal sealed record ProjectionConsumptionCoverage(NativeProjectionAudit Native,LanguageProjectionAudit Language,NfoProjectionAudit Nfo,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ResumeOutputAudit? ResumeOutput=null);
internal sealed record PreparationCoverageSummary(int Profiles,int ReceiptProfiles,int ProjectionProfiles,int PrivateProfiles,long Rows,
    long SourceDigests,bool CrossChecked,string[] Blockers);
internal sealed record PrivateProjectionInput(IReadOnlyDictionary<Guid,DateTimeOffset> Watchlist,MalArchiveConsumed? Archive,
    HistoryPreferencesInput? HistoryPreferences=null,IReadOnlyDictionary<int,string>? PremiereDates=null,
    CollectionProjectionInput? Collections=null,RecommendationProjectionInput? Recommendations=null,ViewingProjectionInput? Viewing=null);
internal sealed record PrivateConsumptionAudit(int WatchlistEntries,int ProjectedPlans,int LinkedMalRecords,
    bool HistoricalMalUsed,string? MalInputFingerprint,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    HistoryPreferencesAudit? HistoryPreferences=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CollectionProjectionAudit? Collections=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RecommendationProjectionAudit? Recommendations=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ViewingProjectionAudit? Viewing=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ResumeHistoryAudit? ResumeHistory=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ResumeVisibilityEvidence? ResumeVisibility=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    NativeResumeEvidence? NativeResume=null);

internal sealed record ViewingSummaryInput(string State,int Count,int Round,int Watched,int Total,bool Activity,int Cycle);
internal sealed record SearchWatchInput(string State,int Count,int Round,bool Activity,bool Pending,string? Paused);
internal sealed record ViewingEntryInput(Guid Season,int Number,int Count,string State);
internal sealed record StoredViewingInput(ViewingSummaryInput? Viewing,SearchWatchInput? Search,ViewingEntryInput[] Entries);
internal sealed record ViewingScopeInput(Guid Id,string Type);
internal sealed record MalViewingProgress(int Count,int? Episodes,bool Rewatching,string Status);
internal sealed record ViewingMalArchiveInput(int Account,bool Complete,IReadOnlyDictionary<int,int> Scores,IReadOnlyDictionary<int,MalViewingProgress> Progress);
internal sealed record ViewingFactSource(ViewingSummaryInput? History,int? MalScore);
internal sealed record ViewingMalMapping(Guid Target,string Type,int? MalId);
internal sealed record ViewingMalComparison(Guid Target,MalViewingProgress Remote,bool? Pending);
internal sealed record LocalWatchSource(Guid Root,string Type,bool Anime,bool NativePlayed,SearchWatchInput? History,
    IReadOnlyList<ViewingMalMapping> Mappings,IReadOnlyList<ViewingMalComparison> Comparisons);
internal sealed record ViewingProjectionInput(IReadOnlyDictionary<Guid,ViewingFactSource> Facts,IReadOnlyDictionary<Guid,LocalWatchSource> Local,
    ViewingMalArchiveInput? Archive,Func<Guid,string,IReadOnlyCollection<ViewingScopeInput>,IReadOnlyDictionary<Guid,StoredViewingInput>> ReadStored,PendingProjectionInput? Pending=null);
internal sealed record PendingCandidateInput(Guid Id,Guid Root,string Type,string Title,int? MalId,bool Ambiguous);
internal sealed record PendingProjectionInput(IReadOnlyCollection<PendingCandidateInput> Candidates,IReadOnlyDictionary<Guid,int> UnknownByRoot,
    IReadOnlyCollection<Guid>? HistoryCandidates=null,Func<Guid,string,IReadOnlyCollection<Guid>>? ReadStoredCandidates=null);
internal sealed record PendingCandidateAudit(int HistoryCandidates,int Eligible,int Excluded,string Fingerprint);
internal sealed record PendingOutputAudit(int Candidates,int Items,int Unknown,bool Connected,string Fingerprint,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PendingCandidateAudit? Coverage=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? UnknownFingerprint=null);
// The writer needs the actual unknown distribution, not just its hash.
internal sealed record PendingMalReplay(Scope Scope,int Account,PendingOutputAudit Audit,JsonElement Output,
    IReadOnlyDictionary<Guid,int> UnknownByRoot,IReadOnlyCollection<Guid> HistoryCandidates,
    IReadOnlyCollection<PendingCandidateInput> Candidates,MalArchiveConsumed? Archive=null,
    Func<Guid,string,IReadOnlyCollection<Guid>>? ReadStoredCandidates=null);
internal sealed record FinalOutputConsumption(Scope Scope,string Revision,ResumeHistoryAudit Resume,PendingOutputAudit Pending);
internal sealed record ViewingProjectionAudit(int Rows,int WithViewingHistory,int WithSearchHistory,int MalMappings,int MalComparisons,
    int UnknownComparisons,int UnprojectedMappings,int ResumeOverrides,bool HistoricalArchive,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PendingOutputAudit? Pending=null);

// Capture the actual inputs to recommendation frames, not a copy of the
// projected frame. Verify ordinary summaries against durable history.
// Legacy repair fallback remains explicitly unresolved.
internal sealed record RecommendationHistoryInput(string? State,string? Paused,bool? LocalActivity);
internal sealed record StoredRecommendationInput(bool RequiresLegacy,RecommendationHistoryInput? Summary);
internal sealed record RecommendationFrameSource(bool Anime,int? MalId,bool LegacyFallback,RecommendationHistoryInput? History);
internal sealed record RecommendationProjectionInput(IReadOnlyDictionary<Guid,RecommendationFrameSource> Frames,
    Func<Guid,string,StoredRecommendationInput> ReadStored);
internal sealed record RecommendationProjectionAudit(int Roots,int DurableSummaries,int NoHistory,int LegacyFallbacks,int Resuming);

// Request-local positive playback index, not native Played flags or MAL dates.
// The pure adapters read already persisted JSON and never acquire service
// locks, perform I/O or mutate the live history cache under the SQLite writer.
internal sealed record PlaybackHistoryInput(DateTimeOffset LastPlayed,string State,int Count,int Round,bool MalPending,string? MalStatus);
internal sealed record CarouselPreferenceInput(JsonElement Rules,int UnsupportedDefinitions);
internal sealed record HistoryPreferencesInput(IReadOnlyDictionary<Guid,PlaybackHistoryInput> History,
    JsonElement CarouselRules,Func<Guid,string,PlaybackHistoryInput?> ReadStoredHistory,
    Func<string?,CarouselPreferenceInput> ReadStoredPreferences);
internal sealed record HistoryPreferencesAudit(int HistoryRecords,int PlaybackRoots,int ProjectedHistory,
    int PreferenceRecords,int SupportedCarousels,int UnsupportedCarousels);
internal sealed record PreparationJournalState(Scope Scope,State Private,State Shared);
internal enum PreparationSourceKind { History=1,Watchlist=2,Preferences=3,MalArchive=4,NativeListing=5,NativeFamily=6,NativeResume=7,Nfo=8,Language=9,Configuration=10,AccessPolicy=11 }
internal sealed record PreparationSourceDigest(PreparationSourceKind Kind,int Records,string Fingerprint);
// Captured by the trusted host via a fresh native user-policy read.
// No raw policy, credential, or user token is stored.
internal sealed record PreparationAccessObservation(Scope Scope,string Fingerprint);
internal sealed record PreparationSourceReceipt(int Version,Scope Scope,string Revision,int Rows,PreparationJournalState Journal,
    PreparationSourceDigest[] Sources,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PrivateConsumptionAudit? Consumption=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ProjectionConsumptionCoverage? Projection=null);

internal sealed partial class EngineStore
{
    // An optional, separately versioned experimental staging table. Not part
    // of the authoritative engine schema or the v2 read anchor.
    private const string PreparationReceiptDdl="""
CREATE TABLE IF NOT EXISTS united_preparation_receipt (
 server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL,
 payload TEXT NOT NULL, payload_hash TEXT NOT NULL,
 PRIMARY KEY(server,profile),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
""";
    private static bool ReceiptHash(string? value)=>value is {Length:64}&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string ReceiptDigest(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    internal static PreparationJournalState CapturePreparationJournal(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        Validate(scope);if(scope.IsShared)throw new ArgumentException("Expected private preparation");
        return new(scope,Read(db,tx,scope),Read(db,tx,scope.Shared));
    }
    private static bool JournalMatches(SqliteConnection db,SqliteTransaction tx,PreparationJournalState expected)
        =>CapturePreparationJournal(db,tx,expected.Scope)==expected;
    private static bool ReceiptHeadMatches(SqliteConnection db,SqliteTransaction tx,PreparationSourceReceipt receipt)
    {
        using var c=Command(db,tx,"SELECT p.revision,p.row_count,v.revision FROM profiles p JOIN united_view_read_state v ON p.server=v.server AND p.profile=v.profile WHERE p.server=$s AND p.profile=$p",Args(receipt.Scope));
        using var r=c.ExecuteReader();
        return r.Read()&&r.GetString(0)==receipt.Revision&&r.GetInt32(1)==receipt.Rows&&r.GetString(2)==receipt.Revision;
    }
    private static bool ValidReceipt(PreparationSourceReceipt r)
        =>r.Version==1&&r.Scope.Server!=Guid.Empty&&!r.Scope.IsShared&&r.Journal is not null&&r.Journal.Scope==r.Scope&&
          r.Journal.Private is {Prepared:false,Gap:true}&&r.Journal.Shared is not null&&
          ReceiptHash(r.Revision)&&r.Rows is >=0 and <=60000&&r.Sources is {Length:11}&&
          r.Sources.All(s=>s is not null&&s.Records>=0&&ReceiptHash(s.Fingerprint))&&
          r.Sources.Select(s=>s.Kind).SequenceEqual(Enum.GetValues<PreparationSourceKind>())&&
          (r.Projection is null||ValidProjectionCoverage(r.Projection,r.Rows))&&
          (r.Consumption is null||r.Consumption.WatchlistEntries>=0&&r.Consumption.ProjectedPlans>=0&&
           r.Consumption.ProjectedPlans<=r.Rows&&r.Consumption.ProjectedPlans<=r.Consumption.WatchlistEntries&&
           r.Consumption.LinkedMalRecords==r.Sources.Single(s=>s.Kind==PreparationSourceKind.MalArchive).Records&&
           (!r.Consumption.HistoricalMalUsed||r.Consumption.LinkedMalRecords==0)&&
           (r.Consumption.MalInputFingerprint is null?!r.Consumption.HistoricalMalUsed&&r.Consumption.LinkedMalRecords==0:
               ReceiptHash(r.Consumption.MalInputFingerprint))&&
           (r.Consumption.HistoryPreferences is not { } h||
            h.HistoryRecords==r.Sources.Single(s=>s.Kind==PreparationSourceKind.History).Records&&
            h.PlaybackRoots>=0&&h.PlaybackRoots<=h.HistoryRecords&&h.ProjectedHistory>=0&&h.ProjectedHistory<=h.PlaybackRoots&&h.ProjectedHistory<=r.Rows&&
            h.PreferenceRecords==r.Sources.Single(s=>s.Kind==PreparationSourceKind.Preferences).Records&&h.PreferenceRecords is >=0 and <=1&&
            h.SupportedCarousels>=0&&h.UnsupportedCarousels>=0)&&
           (r.Consumption.ResumeVisibility is not { } rv||rv.Scope==r.Scope&&rv.HiddenRoots is >=0 and <=100000&&
            rv.RemovedRoots is >=0 and <=100000&&ReceiptHash(rv.Fingerprint))&&
           (r.Consumption.NativeResume is not { } nr||nr.CompleteForRecheck(r.Scope)&&
            nr.Fingerprint==r.Sources.Single(s=>s.Kind==PreparationSourceKind.NativeResume).Fingerprint&&
            nr.Records==r.Sources.Single(s=>s.Kind==PreparationSourceKind.NativeResume).Records&&
            nr.Visibility==r.Consumption.ResumeVisibility&&nr.HistoryCandidates==r.Consumption.ResumeHistory?.Candidates)&&
           (r.Consumption.ResumeHistory is not { } rh||rh.HistoryRecords==r.Sources.Single(s=>s.Kind==PreparationSourceKind.History).Records&&
            rh.Candidates>=0&&rh.Candidates<=rh.HistoryRecords&&rh.Lookups>=rh.Candidates&&rh.WatchedDecisions>=0&&ReceiptHash(rh.Fingerprint))&&
           (r.Consumption.Collections is not { } c||c.Roots>=0&&c.Collections>=0&&c.Roots+c.Collections<=r.Rows&&
            c.Edges>=0&&c.UnprojectedEdges>=0&&c.CountReads>=0&&c.CountReads<=c.Roots&&c.Badges>=0&&c.Badges<=c.Roots&&c.ZeroCounts>=0&&c.ZeroCounts<=c.CountReads)&&
           (r.Consumption.Recommendations is not { } f||f.Roots>=0&&f.Roots<=r.Rows&&f.DurableSummaries>=0&&f.NoHistory>=0&&f.LegacyFallbacks>=0&&
            f.DurableSummaries+f.NoHistory+f.LegacyFallbacks==f.Roots&&f.Resuming>=0&&f.Resuming<=f.Roots)&&
           (r.Consumption.Viewing is not { } v||v.Rows>=0&&v.Rows<=r.Rows&&
            v.WithViewingHistory>=0&&v.WithViewingHistory<=v.Rows&&v.WithSearchHistory>=0&&v.WithSearchHistory<=v.Rows&&
            v.MalMappings>=0&&v.MalComparisons>=0&&v.MalComparisons<=v.MalMappings&&
            v.UnknownComparisons>=0&&v.UnknownComparisons<=v.MalComparisons&&v.UnprojectedMappings>=0&&v.UnprojectedMappings<=v.MalMappings&&
            v.ResumeOverrides>=0&&v.ResumeOverrides<=v.Rows&&v.HistoricalArchive==r.Consumption.HistoricalMalUsed&&
            (v.Pending is not { } pending||pending.Candidates>=0&&pending.Candidates<=v.Rows&&pending.Items>=0&&pending.Unknown>=0&&
             (long)pending.Items+pending.Unknown<=pending.Candidates&&ReceiptHash(pending.Fingerprint)&&
             (pending.Connected||pending.Candidates==0)&&
             (pending.UnknownFingerprint is null||ReceiptHash(pending.UnknownFingerprint))&&
             (pending.Coverage is not { } pc||pc.HistoryCandidates>=0&&pc.Eligible==pending.Candidates&&pc.Excluded>=0&&
              (long)pc.Eligible+pc.Excluded==pc.HistoryCandidates&&ReceiptHash(pc.Fingerprint)))));

    // Preparation-only proof of the exact ordered output consumed by the
    // catalogue header. The source observation and producer calculation are
    // separate: this audit deliberately does not claim independent replay of
    // raw native/history/visibility inputs.
    private static bool ValidResumeOutput(ResumeOutputAudit audit,int rows)
        =>audit.SourceRows is >=0 and <=ResumeCountLimit&&audit.VisibleRows>=0&&audit.HiddenRows>=0&&
          audit.ExcludedRows>=0&&(long)audit.VisibleRows+audit.HiddenRows+audit.ExcludedRows==audit.SourceRows&&
          (long)audit.VisibleRows+audit.HiddenRows<=rows&&ReceiptHash(audit.Fingerprint);

    internal static ResumeOutputAudit VerifyResumeOutput(Scope scope,JsonElement consumed,JsonElement header,
        IReadOnlyDictionary<Guid,string> authorizedRoots,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            if(scope.IsShared||!HeaderScope(header,scope)||consumed.ValueKind!=JsonValueKind.Object||
               Encoding.UTF8.GetByteCount(consumed.GetRawText())>ResumeBytesLimit||
               consumed.EnumerateObject().Count()!=2||
               !consumed.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(["items","hidden"]))
                throw new PlanCoverageException();
            var roots=new HashSet<Guid>();var visible=new List<JsonElement>();var hidden=new List<JsonElement>();
            foreach(var name in new[]{"items","hidden"})
            {
                var entries=CGet(consumed,name);
                if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()>ResumeCountLimit-roots.Count)
                    throw new PlanCoverageException();
                foreach(var entry in entries.EnumerateArray())
                {
                    cancel.ThrowIfCancellationRequested();
                    var root=ResumeId(entry,"catalog_id");
                    if(!roots.Add(root))throw new PlanCoverageException();
                    if(authorizedRoots.ContainsKey(root))(name=="items"?visible:hidden).Add(entry);
                }
            }
            var expected=JsonSerializer.SerializeToElement(new{items=visible,hidden});
            string? Kind(Scope s,Guid id,bool current)=>s==scope?authorizedRoots.GetValueOrDefault(id):null;
            var checkedExpected=CheckResume(expected,scope,true,Kind,cancel);
            var actual=CheckResume(CGet(header,"resume"),scope,true,Kind,cancel);
            if(checkedExpected.Json!=actual.Json)throw new PlanCoverageException();
            return new(roots.Count,visible.Count,hidden.Count,roots.Count-visible.Count-hidden.Count,ReceiptDigest(actual.Json));
        }
        catch(PlanCoverageException){throw new InvalidDataException("United projected resume differs from observed output");}
    }

    // The final independently replayed rows must produce the exact same
    // authorized header and audit, including rows excluded by catalog ACL.
    // A matching count or a self-comparison of stored JSON is insufficient.
    internal static void VerifyRepeatedResumeProjection(Scope scope,NativeResumeEvidence? consumed,
        ResumeOutputAudit? audit,NativeResumeReplayOutput repeated,JsonElement header,
        IReadOnlyDictionary<Guid,string> authorizedRoots,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        repeated.VerifyAgainst(scope,consumed,cancel);
        if(audit is null||VerifyResumeOutput(scope,repeated.Output,header,authorizedRoots,cancel)!=audit)
            throw new InvalidDataException("United final resume replay output differs");
    }

    private static void VerifyStoredResumeOutput(Scope scope,JsonElement header,IReadOnlyDictionary<Guid,string> authorizedRoots,
        ResumeOutputAudit audit,CancellationToken cancel)
    {
        var actual=VerifyResumeOutput(scope,CGet(header,"resume"),header,authorizedRoots,cancel);
        if(actual.ExcludedRows!=0||actual.VisibleRows!=audit.VisibleRows||actual.HiddenRows!=audit.HiddenRows||
           actual.Fingerprint!=audit.Fingerprint)
            throw new InvalidDataException("United projected resume differs from observed output");
    }

    private static bool ValidProjectionCoverage(ProjectionConsumptionCoverage coverage,int rows)
    {
        if(coverage.Native is not { } n||coverage.Language is not { } l||coverage.Nfo is not { } f)return false;
        return (coverage.ResumeOutput is not { } resume||ValidResumeOutput(resume,rows))&&
            (n.Shared is not { } shared||shared.NativeRecords==n.NativeMedia&&shared.CommonRows==rows&&
                ReceiptHash(shared.NativeFingerprint)&&ReceiptHash(shared.CommonFingerprint)&&
                (shared.ListingFingerprint is null||ReceiptHash(shared.ListingFingerprint)))&&
            n.Rows==rows&&n.NativeMedia>=0&&n.Folders>=0&&n.Collections>=0&&
            (long)n.NativeMedia+n.Folders+n.Collections==rows&&n.Cards>=0&&n.NativeCards>=0&&n.AnimeCards>=0&&
            (long)n.NativeCards+n.AnimeCards==n.Cards&&n.Cards<=3L*rows&&
            l.Rows==n.NativeMedia&&l.Indexed>=0&&l.Unknown>=0&&(long)l.Indexed+l.Unknown==l.Rows&&
            f.CatalogRows>=0&&f.CatalogRows<=n.NativeMedia+n.Folders&&f.Cards==n.AnimeCards&&
            f.Missing>=0&&f.Present>=0&&(long)f.Missing+f.Present==(long)f.CatalogRows+f.Cards&&
            f.MalAirCandidates>=0&&f.MalAirCandidates<=f.CatalogRows&&f.MalAirEnriched>=0&&f.MalAirEnriched<=f.MalAirCandidates;
    }

    // Recount the actual normalized storage shape, independently of the
    // producer counters. Common and personal portions are not interchangeable.
    // Called with matching receipts in the same writer transaction as the
    // family/dependency/external maps; no new authority or state advancement.
    internal static void VerifyPreparationProjectionShape(SqliteConnection db,SqliteTransaction tx,PreparationSourceReceipt receipt,CancellationToken cancel,
        NativeResumeReplayOutput? repeatedResume=null,PendingMalReplay? repeatedPending=null)
    {
        cancel.ThrowIfCancellationRequested();
        if(repeatedResume is not null&&receipt.Projection?.ResumeOutput is null)
            throw new InvalidDataException("United final resume replay output differs");
        if(repeatedPending is not null&&(receipt.Projection is null||receipt.Consumption?.Viewing?.Pending is null))
            throw new InvalidDataException("United final pending MAL replay differs");
        if(receipt.Projection is not { } projection)return; // old receipts stay diagnostic-only
        if(!ValidProjectionCoverage(projection,receipt.Rows))throw new InvalidDataException("United preparation coverage mismatch");
        int rows=0,media=0,folders=0,collections=0,roots=0,nativeRoots=0,cards=0,animeCards=0,animeRows=0;
        int facts=0,local=0,watch=0,history=0,flags=0,plans=0;
        var resumeRoots=projection.ResumeOutput is null?null:new Dictionary<Guid,string>();
        var commonHashes=projection.Native.Shared is null?null:new Dictionary<Guid,string>();
        using var c=Command(db,tx,"SELECT p.item,s.json,p.personal_json FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=$s AND p.profile=$p",Args(receipt.Scope));
        using var r=c.ExecuteReader();
        while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            using var common=JsonDocument.Parse(r.GetString(1));using var personal=JsonDocument.Parse(r.GetString(2));
            var a=common.RootElement;var b=personal.RootElement;
            if(++rows>receipt.Rows||CText(a,"id")!=r.GetString(0))throw new InvalidDataException("United preparation coverage mismatch");
            if(commonHashes is not null)commonHashes.Add(Guid.Parse(r.GetString(0)),ProjectionRowCodec.Hash(r.GetString(1)));
            var native=CText(a,"nativeType");var type=CText(a,"type");
            bool isMedia=native is "Movie" or "Series" or "Season";
            bool isRoot=type is "Movie" or "Series";
            if(isMedia)media++;else if(native=="Folder")folders++;else if(native=="BoxSet")collections++;else throw new InvalidDataException("United preparation coverage mismatch");
            if(isRoot)
            {
                roots++;
                if(resumeRoots is not null)resumeRoots.Add(Guid.Parse(r.GetString(0)),type!);
            }
            if(native is "Movie" or "Series")nativeRoots++;
            if(CTrue(b,"anime"))animeRows++;
            if(CGet(a,"flags").ValueKind==JsonValueKind.Object)flags++;
            if(CGet(a,"facts").ValueKind==JsonValueKind.Object&&CGet(b,"facts").ValueKind==JsonValueKind.Object)facts++;
            if(CGet(b,"localWatch").ValueKind==JsonValueKind.Object)local++;
            if(CGet(b,"watch").ValueKind==JsonValueKind.Object)watch++;
            if(CGet(b,"history").ValueKind==JsonValueKind.Object)history++;
            if(CGet(b,"plannedAt").ValueKind==JsonValueKind.String)plans++;
            void Card(JsonElement value)
            {
                if(value.ValueKind!=JsonValueKind.Object||CGet(value,"anime").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("United preparation coverage mismatch");
                cards++;if(CTrue(value,"anime"))animeCards++;
            }
            if(CGet(b,"card") is var card&&card.ValueKind!=JsonValueKind.Undefined)Card(card);
            var variants=CGet(b,"cardVariants");if(variants.ValueKind!=JsonValueKind.Undefined)
            {
                if(variants.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("United preparation coverage mismatch");
                foreach(var variant in variants.EnumerateObject())Card(variant.Value);
            }
        }
        r.Close();
        if(projection.Native.Shared is { } shared&&(commonHashes!.Count!=shared.CommonRows||
           SharedMetadataConsumption.Fingerprint(receipt.Scope,"common",commonHashes)!=shared.CommonFingerprint))
            throw new InvalidDataException("United stored common metadata differs from consumed projection");
        if(projection.ResumeOutput is not null||receipt.Consumption?.Viewing?.Pending is not null)
        {
            using var headerCommand=Command(db,tx,"SELECT header_json FROM profiles WHERE server=$s AND profile=$p",Args(receipt.Scope));
            if(headerCommand.ExecuteScalar() is not string rawHeader)
                throw new InvalidDataException("United projected resume differs from observed output");
            using var headerDocument=JsonDocument.Parse(rawHeader);
            if(projection.ResumeOutput is { } resumeAudit)
            {
                if(repeatedResume is null)VerifyStoredResumeOutput(receipt.Scope,headerDocument.RootElement,resumeRoots!,resumeAudit,cancel);
                else VerifyRepeatedResumeProjection(receipt.Scope,receipt.Consumption?.NativeResume,resumeAudit,
                    repeatedResume,headerDocument.RootElement,resumeRoots!,cancel);
            }
            if(receipt.Consumption?.Viewing?.Pending is { } pendingAudit)
            {
                var pending=CGet(headerDocument.RootElement,"pendingMal");
                if(pending.ValueKind!=JsonValueKind.Object||ReceiptDigest(CanonicalFamilyRow(pending,PendingReportBytes))!=pendingAudit.Fingerprint)
                    throw new InvalidDataException("United projected pending MAL differs from source");
                if(repeatedPending is not null)
                {
                    VerifyRepeatedPendingProjection(receipt.Scope,pendingAudit,repeatedPending,headerDocument.RootElement,cancel);
                    if(resumeRoots is null||repeatedPending.UnknownByRoot.Keys.Any(id=>!resumeRoots.ContainsKey(id)))
                        throw new InvalidDataException("United final pending MAL unknown root outside projection");
                }
            }
        }
        var n=projection.Native;var l=projection.Language;var f=projection.Nfo;var p=receipt.Consumption;
        if(rows!=receipt.Rows||n.NativeMedia!=media||n.Folders!=folders||n.Collections!=collections||
           n.Cards!=cards||n.AnimeCards!=animeCards||l.Rows!=flags||f.CatalogRows!=animeRows||
           facts!=media||local!=media||watch!=nativeRoots||
           p is not null&&(p.ProjectedPlans!=plans||
              p.HistoryPreferences is { } h&&h.ProjectedHistory!=history||
              p.Collections is { } co&&(co.Roots!=roots||co.Collections!=collections)||
              p.Recommendations is { } re&&re.Roots!=nativeRoots||
              p.Viewing is { } v&&v.Rows!=media))
            throw new InvalidDataException("United preparation coverage mismatch");
    }

    internal static PreparationCoverageSummary SummarizePreparationCoverage(Guid server,IReadOnlyDictionary<Guid,string> expected,
        IReadOnlyCollection<PreparationSourceReceipt> receipts,SharedFamilyStageSummary? family,SharedExternalSummary? external,
        SharedNativeMetadataAudit? nativeMetadata,NfoWatcherCoverage? watchers,IReadOnlyCollection<PrivateDependencyStageSummary> dependencies,
        IReadOnlyCollection<FinalOutputConsumption>? outputSources=null,IReadOnlyCollection<FinalSharedMetadataConsumption>? sharedSources=null)
    {
        var blockers=new SortedSet<string>(StringComparer.Ordinal)
        {
            // Actual output source replay can discharge its two blockers;
            // it cannot prove the other producer or ingress domains.
            "source-consumption-proof","shared-metadata-coverage","authoritative-publication-not-integrated",
            "resume-output-consumption","pending-mal-output-consumption","nfo-event-delivery"
        };
        bool setMatches=server!=Guid.Empty&&expected.Count>0&&expected.Keys.All(x=>x!=Guid.Empty)&&
            receipts.Count==expected.Count&&receipts.Select(x=>x.Scope.Profile).Distinct().Count()==receipts.Count&&
            receipts.All(r=>r.Scope.Server==server&&expected.TryGetValue(r.Scope.Profile,out var revision)&&r.Revision==revision&&ValidReceipt(r));
        if(!setMatches)blockers.Add("profile-receipt-coverage");
        if(setMatches&&outputSources is not null&&outputSources.Count==expected.Count&&
           outputSources.Select(x=>x.Scope.Profile).ToHashSet().SetEquals(expected.Keys)&&
           outputSources.All(x=>x.Scope.Server==server&&x.Revision==expected[x.Scope.Profile]))
        {
            var byProfile=receipts.ToDictionary(x=>x.Scope.Profile);
            if(outputSources.All(x=>x.Resume==byProfile[x.Scope.Profile].Consumption?.ResumeHistory))
                blockers.Remove("resume-output-consumption");
            if(outputSources.All(x=>x.Pending==byProfile[x.Scope.Profile].Consumption?.Viewing?.Pending))
                blockers.Remove("pending-mal-output-consumption");
        }
        if(setMatches&&sharedSources is not null&&sharedSources.Count==expected.Count&&
           sharedSources.Select(x=>x.Scope.Profile).ToHashSet().SetEquals(expected.Keys)&&
           sharedSources.All(x=>x.Scope.Server==server&&x.Revision==expected[x.Scope.Profile]))
        {
            var byProfile=receipts.ToDictionary(x=>x.Scope.Profile);
            if(sharedSources.All(x=>x.Audit.ListingFingerprint is not null&&
                ReceiptHash(x.Audit.ListingFingerprint)&&x.Audit==byProfile[x.Scope.Profile].Projection?.Native.Shared))
                blockers.Remove("shared-metadata-coverage");
        }
        int projections=receipts.Count(r=>r.Projection is not null);
        int privates=receipts.Count(r=>r.Consumption is {HistoryPreferences:not null,Collections:not null,Recommendations:not null,Viewing:not null});
        if(projections!=expected.Count)blockers.Add("projection-consumption");
        if(receipts.Count(r=>r.Projection?.Native.Shared is not null)!=expected.Count)
            blockers.Add("shared-metadata-consumption-coverage");
        if(receipts.Count(r=>r.Projection?.ResumeOutput is not null)!=expected.Count)
            blockers.Add("resume-header-consumption");
        if(receipts.Count(r=>r.Consumption?.ResumeHistory is not null)!=expected.Count)
            blockers.Add("resume-history-coverage");
        if(receipts.Count(r=>r.Consumption?.ResumeVisibility is not null)!=expected.Count)
            blockers.Add("resume-visibility-coverage");
        if(receipts.Count(r=>r.Consumption?.NativeResume is not null)!=expected.Count)
            blockers.Add("native-resume-recheck-coverage");
        if(receipts.Count(r=>r.Consumption?.Viewing?.Pending is not null)!=expected.Count)
            blockers.Add("pending-mal-header-consumption");
        if(receipts.Count(r=>r.Consumption?.Viewing?.Pending?.Coverage is not null)!=expected.Count)
            blockers.Add("pending-mal-candidate-coverage");
        if(privates!=expected.Count)blockers.Add("private-consumption");
        if(watchers?.AllCovered!=true)blockers.Add("nfo-watcher-coverage");
        if(family is null||family.Profiles!=expected.Count||external is null||nativeMetadata is null||
           nativeMetadata.Records!=(long)family.Movies+family.Series+family.Seasons+family.Episodes||
           watchers?.Candidates!=external.NfoCandidates)blockers.Add("shared-source-coverage");
        if(family?.UnsupportedProjectedRows>0)blockers.Add("unsupported-native-projection");
        if(family?.UnprojectedRoots>0)blockers.Add("unprojected-native-roots");
        if(external?.UnattributedNfo>0||external?.NativeWithoutPath>0||external?.UnmappedLanguage>0)blockers.Add("unresolved-external-dependencies");
        if(dependencies.Count!=expected.Count||!dependencies.Select(x=>x.Profile).ToHashSet().SetEquals(expected.Keys))blockers.Add("private-dependency-coverage");
        if(dependencies.Any(x=>x.Unresolved>0))blockers.Add("unresolved-private-dependencies");
        if(receipts.Any(r=>r.Consumption?.Viewing?.UnprojectedMappings>0))blockers.Add("unprojected-viewing-mal-mappings");
        if(receipts.Any(r=>r.Consumption?.Collections is { } c&&(c.UnprojectedEdges>0||c.ZeroCounts>0)))blockers.Add("unresolved-collection-projection");
        if(receipts.Any(r=>r.Consumption?.Recommendations?.LegacyFallbacks>0))blockers.Add("legacy-recommendation-history");
        if(receipts.Any(r=>r.Consumption?.HistoryPreferences?.UnsupportedCarousels>0))blockers.Add("unsupported-carousel-definitions");
        if(receipts.Any(r=>r.Consumption?.HistoricalMalUsed==true))blockers.Add("historical-mal-consumption");
        if(setMatches&&projections==expected.Count&&family is not null&&
           (receipts.Sum(r=>(long)r.Projection!.Native.NativeMedia)!=family.ProjectedNativeRows||
            receipts.Sum(r=>(long)r.Projection!.Native.Folders)!=family.UnsupportedProjectedRows))
            blockers.Add("cross-profile-projection-coverage");
        return new(expected.Count,receipts.Count,projections,privates,receipts.Sum(r=>(long)r.Rows),
            receipts.Sum(r=>(long)r.Sources.Length),setMatches&&projections==expected.Count&&privates==expected.Count&&
            !blockers.Contains("cross-profile-projection-coverage")&&!blockers.Contains("shared-source-coverage")&&!blockers.Contains("private-dependency-coverage"),blockers.ToArray());
    }

    private static PreparationSourceDigest[] PrivateSourceDigests(Scope scope,OwnedSourceObservation owned,MalLinkObservation link,MalArchiveObservation mal)
    {
        if(scope.IsShared||owned.Scope!=scope||mal.Scope!=scope||link.Account!=mal.Account||
           owned.Domains.Count!=3||!owned.Domains.Select(d=>d.Domain).ToHashSet().SetEquals([Domain.History,Domain.Watchlist,Domain.Preferences])||
           !ReceiptHash(mal.Fingerprint)||link.Account<0||mal.Records<0||link.Account==0&&mal.Records!=0)
            throw new InvalidDataException("United private source coverage differs");
        PreparationSourceDigest Owned(Domain domain,PreparationSourceKind kind)
        {
            var d=owned.Domains.Single(x=>x.Domain==domain);return new(kind,d.Records,d.Fingerprint);
        }
        return [
            Owned(Domain.History,PreparationSourceKind.History),
            Owned(Domain.Watchlist,PreparationSourceKind.Watchlist),
            Owned(Domain.Preferences,PreparationSourceKind.Preferences),
            new(PreparationSourceKind.MalArchive,mal.Records,
                ReceiptDigest(JsonSerializer.Serialize(new{link.Account,link.Username,mal.Fingerprint})))
        ];
    }

    // Recompute actual source rows in the FINAL staging snapshot, not merely
    // journal counters or the earlier source receipt. Same-count direct
    // source mutations are rejected even if no ingress event was delivered.
    internal static PreparationSourceDigest[] ReadPrivateSourceDigests(SqliteConnection db,SqliteTransaction tx,
        Scope scope,MalLinkObservation link,CancellationToken cancel)
    {
        var owned=ObserveOwnedSources(db,tx,scope,cancel)
            ??throw new InvalidDataException("United final owned source observation incomplete");
        var mal=ObserveMalArchive(db,tx,scope,link.Account,cancel)
            ??throw new InvalidDataException("United final MAL archive observation incomplete");
        return PrivateSourceDigests(scope,owned,link,mal);
    }

    internal static void VerifyRepeatedNativeListings(Guid server,IReadOnlyCollection<PreparationSourceReceipt> receipts,
        IReadOnlyDictionary<Guid,NativeListingEvidence> repeated,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(server==Guid.Empty||receipts.Count==0||receipts.Count!=repeated.Count||
           receipts.Select(r=>r.Scope.Profile).Distinct().Count()!=receipts.Count)
            throw new InvalidDataException("United final native listing coverage differs");
        foreach(var receipt in receipts)
        {
            cancel.ThrowIfCancellationRequested();
            if(!ValidReceipt(receipt)||receipt.Scope.Server!=server||
               !repeated.TryGetValue(receipt.Scope.Profile,out var listing)||listing is null||listing.Scope!=receipt.Scope||
               !ReceiptHash(listing.Fingerprint)||listing.Queries is <1 or >8192||listing.Records is <0 or >2000000)
                throw new InvalidDataException("United final native listing coverage differs");
            var consumed=receipt.Sources.Single(x=>x.Kind==PreparationSourceKind.NativeListing);
            if(consumed.Records!=listing.Records||consumed.Fingerprint!=listing.Fingerprint)
                throw new InvalidDataException("United final native listing changed");
        }
    }

    internal static void VerifyRepeatedNativeFamilies(Guid server,IReadOnlyCollection<PreparationSourceReceipt> receipts,
        IReadOnlyDictionary<Guid,NativeFamilyEvidence> repeated,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(server==Guid.Empty||receipts.Count==0||receipts.Count!=repeated.Count||
           receipts.Select(r=>r.Scope.Profile).Distinct().Count()!=receipts.Count)
            throw new InvalidDataException("United final native family coverage differs");
        foreach(var receipt in receipts)
        {
            cancel.ThrowIfCancellationRequested();
            if(!ValidReceipt(receipt)||receipt.Scope.Server!=server||
               !repeated.TryGetValue(receipt.Scope.Profile,out var family)||family is null||family.Scope!=receipt.Scope||
               !ReceiptHash(family.Fingerprint)||family.Episodes is <0 or >1000000||
               family.CollectionRoots is <0 or >60000||family.CollectionEdges is <0 or >1000000)
                throw new InvalidDataException("United final native family coverage differs");
            var consumed=receipt.Sources.Single(x=>x.Kind==PreparationSourceKind.NativeFamily);
            if(consumed.Records!=family.Episodes||consumed.Fingerprint!=family.Fingerprint)
                throw new InvalidDataException("United final native family changed");
        }
    }

    internal static void VerifyRepeatedAccessPolicies(Guid server,IReadOnlyCollection<PreparationSourceReceipt> receipts,
        IReadOnlyDictionary<Guid,PreparationAccessObservation> repeated,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(server==Guid.Empty||receipts.Count==0||receipts.Count!=repeated.Count||
           receipts.Select(r=>r.Scope.Profile).Distinct().Count()!=receipts.Count)
            throw new InvalidDataException("United final access policy coverage differs");
        foreach(var receipt in receipts)
        {
            cancel.ThrowIfCancellationRequested();
            if(!ValidReceipt(receipt)||receipt.Scope.Server!=server||
               !repeated.TryGetValue(receipt.Scope.Profile,out var policy)||policy is null||policy.Scope!=receipt.Scope||
               !ReceiptHash(policy.Fingerprint))
                throw new InvalidDataException("United final access policy coverage differs");
            var consumed=receipt.Sources.Single(x=>x.Kind==PreparationSourceKind.AccessPolicy);
            if(consumed.Records!=1||consumed.Fingerprint!=policy.Fingerprint)
                throw new InvalidDataException("United final access policy changed");
        }
    }

    internal static void VerifyCurrentPrivateSources(SqliteConnection db,SqliteTransaction tx,
        PreparationSourceReceipt receipt,MalLinkObservation? repeatedLink,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(!ValidReceipt(receipt))throw new InvalidDataException("United final private source receipt invalid");
        string header;
        using(var c=Command(db,tx,"SELECT header_json FROM profiles WHERE server=$s AND profile=$p AND revision=$r",
            Args(receipt.Scope,("$r",receipt.Revision))))
            header=c.ExecuteScalar() as string??throw new InvalidDataException("United final private source header missing");
        using var doc=JsonDocument.Parse(header);
        var link=MalLinkObservation.FromHeader(doc.RootElement);
        if(link is null||!HeaderScope(doc.RootElement,receipt.Scope)||repeatedLink is not null&&repeatedLink!=link)
            throw new InvalidDataException("United final MAL link differs from prepared profile");
        var actual=ReadPrivateSourceDigests(db,tx,receipt.Scope,link,cancel);
        if(!receipt.Sources.Take(actual.Length).SequenceEqual(actual))
            throw new InvalidDataException("United final private source content differs from receipt");
    }

    internal static PreparationSourceReceipt ComposePreparationReceipt(PreparationJournalState journal,string revision,int rows,
        OwnedSourceObservation owned,MalLinkObservation link,MalArchiveObservation mal,ProducerSourceObservation producer,
        PrivateConsumptionAudit? consumption=null)
    {
        var scope=journal.Scope;
        if(owned.Scope!=scope||mal.Scope!=scope||producer.Scope!=scope||producer.Listing.Scope!=scope||
           producer.Family.Scope!=scope||producer.Resume.Scope!=scope||producer.External.Scope!=scope||link.Account!=mal.Account||
           owned.Domains.Count!=3||!owned.Domains.Select(d=>d.Domain).ToHashSet().SetEquals([Domain.History,Domain.Watchlist,Domain.Preferences]))
            throw new InvalidDataException("Preparation source scope or coverage mismatch");

        var e=producer.External;
        PreparationSourceDigest[] digests=[
            ..PrivateSourceDigests(scope,owned,link,mal),
            new(PreparationSourceKind.NativeListing,producer.Listing.Records,producer.Listing.Fingerprint),
            new(PreparationSourceKind.NativeFamily,producer.Family.Episodes,producer.Family.Fingerprint),
            new(PreparationSourceKind.NativeResume,checked(producer.Resume.ResumeRows+producer.Resume.FallbackRows+producer.Resume.NextUpRows+producer.Resume.HistoryCandidates),producer.Resume.Fingerprint),
            new(PreparationSourceKind.Nfo,e.Nfo.Candidates,e.Nfo.Fingerprint),
            new(PreparationSourceKind.Language,e.Language.Count,e.Language.Fingerprint),
            new(PreparationSourceKind.Configuration,1,e.Configuration.ToLowerInvariant()),
            new(PreparationSourceKind.AccessPolicy,1,producer.Policy.ToLowerInvariant())
        ];
        if(!ReceiptHash(mal.Fingerprint)||link.Account<0||mal.Records<0||link.Account==0&&mal.Records!=0)
            throw new InvalidDataException("Invalid MAL preparation evidence");
        if(producer.Resume.Visibility is { } visibility)
        {
            ResumeVisibilityEvidence.Verify(scope,visibility,visibility);
            if(visibility.HiddenRoots!=producer.Resume.HiddenRoots||visibility.RemovedRoots!=producer.Resume.RemovedRoots)
                throw new InvalidDataException("United resume visibility counts differ from producer");
            if(consumption is not null)consumption=consumption with{ResumeVisibility=visibility};
        }
        if(producer.Resume.ReplayVerified&&consumption is not null)
        {
            if(!producer.Resume.CompleteForRecheck(scope)||consumption.ResumeHistory?.Candidates!=producer.Resume.HistoryCandidates)
                throw new InvalidDataException("United native resume consumption incomplete");
            consumption=consumption with{NativeResume=producer.Resume};
        }
        var receipt=new PreparationSourceReceipt(1,scope,revision,rows,journal,digests,consumption,producer.Projection);
        if(!ValidReceipt(receipt))throw new InvalidDataException("Invalid preparation receipt");
        return receipt;
    }
    // Compare the actual request-local watchlist with the durable source,
    // then verify every stored projected date, including its absence.
    // MAL must match BOTH the exact archive consumed by the producer and
    // the normalized wire entry hashes derived from that same stored archive.
    // A disconnected historical archive is explicitly unresolved, not proof
    // of an empty MAL domain. Never upgrade these diagnostics to checkpoints.
    internal static PrivateConsumptionAudit VerifyPrivateProjectionConsumption(SqliteConnection db,SqliteTransaction tx,
        Scope scope,JsonElement header,IEnumerable<string> rows,PrivateProjectionInput input,
        MalLinkObservation link,MalArchiveObservation mal,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||mal.Scope!=scope||mal.Account!=link.Account||!link.MatchesHeader(header)||!HeaderScope(header,scope))
            throw new InvalidDataException("Private projection consumption scope mismatch");
        var planned=new Dictionary<Guid,DateTimeOffset>();
        using(var c=Command(db,tx,"SELECT json FROM source_records WHERE domain='watchlist' AND owner=$p AND record_key='state'",("$p",scope.P)))
            if(c.ExecuteScalar() is string raw)
            {
                using var doc=JsonDocument.Parse(raw);var entries=CGet(doc.RootElement,"Entries");
                if(entries.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid stored watchlist entries");
                foreach(var e in entries.EnumerateObject())
                {
                    cancel.ThrowIfCancellationRequested();
                    if(!Guid.TryParse(e.Name,out var id)||id==Guid.Empty||e.Value.ValueKind!=JsonValueKind.String||
                       !e.Value.TryGetDateTimeOffset(out var at)||!planned.TryAdd(id,at)||planned.Count>PrivateDependencyInventory.Limit)
                        throw new InvalidDataException("Invalid stored watchlist entries");
                }
            }
        if(planned.Count!=input.Watchlist.Count||planned.Any(x=>!input.Watchlist.TryGetValue(x.Key,out var at)||at!=x.Value))
            throw new InvalidDataException("United consumed watchlist differs from stored source");
        int projected=0;var seen=new HashSet<Guid>();
        foreach(var json in rows)
        {
            cancel.ThrowIfCancellationRequested();using var doc=JsonDocument.Parse(json);var row=doc.RootElement;
            if(!Guid.TryParseExact(CText(row,"id"),"N",out var id)||id==Guid.Empty||!seen.Add(id)||seen.Count>FullProjectionCodec.MaxRows)
                throw new InvalidDataException("Invalid watchlist projection identity");
            var date=CGet(row,"plannedAt");
            if(planned.TryGetValue(id,out var expected))
            {
                if(date.ValueKind!=JsonValueKind.String||!date.TryGetDateTimeOffset(out var actual)||actual!=expected)
                    throw new InvalidDataException("United projected watchlist differs from stored source");
                projected++;
            }
            else if(date.ValueKind!=JsonValueKind.Undefined)
                throw new InvalidDataException("United projected watchlist differs from stored source");
        }
        try
        {
            var checkedMal=CheckMalHeader(CGet(header,"mal"),link.Account,cancel);
            if(link.Account==0)
            {
                if(checkedMal.Complete||mal.Records!=0||mal.Content is not null||
                   input.Archive is null&&input.PremiereDates is {Count:>0}||
                   input.Archive is { } legacy&&(legacy.Profile!=scope.Profile||legacy.Account<=0||!ReceiptHash(legacy.Fingerprint)))
                    throw new InvalidDataException("Invalid disconnected MAL consumption");
                return new(planned.Count,projected,0,input.Archive is not null,input.Archive?.Fingerprint);
            }
            if(mal.Content is null||input.Archive!=mal.Content||!checkedMal.Complete||checkedMal.Versions.Count!=mal.Records)
                throw new InvalidDataException("United consumed MAL archive differs from stored source");
            var domain="mal-archive:"+scope.P+":"+link.Account.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var meta=ParseMeta(ReadArchiveRow(db,tx,domain,scope.P,"meta")??throw new InvalidDataException("Missing MAL dependency archive"),link.Account);
            if(checkedMal.AsOf!=meta.AsOf)throw new InvalidDataException("United projected MAL archive differs from stored source");
            int count=0;var premieres=new Dictionary<int,string>();
            using(var cmd=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain=$d AND owner=$p AND record_key<>'meta' ORDER BY record_key COLLATE BINARY",("$d",domain),("$p",scope.P)))
            using(var r=cmd.ExecuteReader())while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();int id=MalKey(r.GetString(0));using var doc=JsonDocument.Parse(r.GetString(1));
                var info=CGet(doc.RootElement,"list_status");
                var premiere=CGet(CGet(doc.RootElement,"node"),"start_date");
                if(premiere.ValueKind==JsonValueKind.String)premieres.Add(id,premiere.GetString()??"");
                int? Number(string field,int max=int.MaxValue)
                {
                    var v=CGet(info,field);return v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>=0&&n<=max?n:null;
                }
                var entry=new WireMalEntry(id,CText(info,"status"),Number("score",10)??0,Number("num_episodes_watched"),
                    Number("num_times_rewatched"),CTrue(info,"is_rewatching"));
                var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)));
                if(!checkedMal.Versions.TryGetValue(id,out var version)||version!=digest)
                    throw new InvalidDataException("United projected MAL archive differs from stored source");
                count++;
            }
            if(count!=mal.Records)throw new InvalidDataException("United projected MAL archive differs from stored source");
            if(input.PremiereDates is null||premieres.Count!=input.PremiereDates.Count||
               premieres.Any(x=>!input.PremiereDates.TryGetValue(x.Key,out var value)||value!=x.Value))
                throw new InvalidDataException("United consumed MAL premiere dates differ from stored source");
            return new(planned.Count,projected,mal.Records,false,mal.Content.Fingerprint);
        }
        catch(PlanCoverageException){throw new InvalidDataException("United projected MAL archive differs from stored source");}
    }
    // All stored titles are consumed, including titles no longer visible.
    // Native identity/index lookups were captured before the SQLite writer.
    internal static ResumeHistoryAudit VerifyResumeHistory(Scope scope,ResumeHistoryProof proof,
        IReadOnlyDictionary<Guid,StoredResumeTitle> stored,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        InvalidDataException Invalid()=>new("United durable resume history differs from observed inputs");
        if(scope.IsShared||stored.Count>PrivateDependencyInventory.Limit||proof.Candidates.Length>100000||
           proof.Lookups.Length>1000000||proof.Watched.Length>300000)throw Invalid();
        bool ValidNative(ResumeNativeIdentity n,Guid item)=>n.Item==item&&n.Root!=Guid.Empty&&
            (n.Type=="Movie"?n.Root==item&&n.Season==0&&n.Episode==0:n.Type=="Episode"&&n.Root!=item);
        var lookups=new Dictionary<(Guid,Guid),ResumeNativeIdentity?>();
        foreach(var l in proof.Lookups)
            if(l.Catalog==Guid.Empty||l.Item==Guid.Empty||l.Native is { } n&&!ValidNative(n,l.Item)||
               !lookups.TryAdd((l.Catalog,l.Item),l.Native))throw Invalid();
        var expected=new Dictionary<Guid,ResumeHistoryInput>();
        var decisions=new Dictionary<Guid,ResumeWatchedDecision>();
        foreach(var d in proof.Watched)
            if(d.Item==Guid.Empty||d.Native is { } n&&!ValidNative(n,d.Item)||d.Native is null&&d.Watched||!decisions.TryAdd(d.Item,d))throw Invalid();
        var matchedWatched=new HashSet<Guid>();
        var watchedByRoot=decisions.Values.Where(d=>d.Native is not null).ToLookup(d=>d.Native!.Root);
        int entries=0;
        foreach(var (root,title) in stored)
        {
            cancel.ThrowIfCancellationRequested();
            if(root==Guid.Empty||title.Entries is null||title.LastPlayback==DateTimeOffset.MinValue)throw Invalid();
            var items=new Dictionary<Guid,StoredResumeEntry>();
            var eligible=new List<(StoredResumeEntry Entry,ResumeNativeIdentity Native)>();
            foreach(var entry in title.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if(++entries>1000000||entry.Item==Guid.Empty||entry.Position<0||
                   entry.State is not ("watched" or "unwatched" or "started")||!items.TryAdd(entry.Item,entry))throw Invalid();
                if(title.LastPlayback is null||entry.State=="watched")continue;
                if(!lookups.Remove((root,entry.Item),out var native))throw Invalid();
                if(native is not null)eligible.Add((entry,native));
            }
            if(title.LastPlayback is { } last&&eligible.Count>0)
            {
                var best=eligible.OrderByDescending(x=>x.Entry.State=="started").ThenByDescending(x=>x.Entry.LastStarted)
                    .ThenBy(x=>x.Native.Season).ThenBy(x=>x.Native.Episode).First();
                if(!expected.TryAdd(root,new(root,best.Entry.Item,best.Entry.Position,last)))throw Invalid();
            }
            foreach(var d in watchedByRoot[root])
            {
                if(d.Watched!=(items.TryGetValue(d.Item,out var entry)&&entry.State=="watched"))throw Invalid();
                matchedWatched.Add(d.Item);
            }
        }
        if(lookups.Count!=0||decisions.Values.Any(d=>d.Watched&&!matchedWatched.Contains(d.Item))||
           expected.Count!=proof.Candidates.Length)throw Invalid();
        var seen=new HashSet<Guid>();
        DateTimeOffset? previous=null;
        foreach(var candidate in proof.Candidates)
        {
            if(!seen.Add(candidate.Catalog)||!expected.TryGetValue(candidate.Catalog,out var e)||e!=candidate||
               previous is { } at&&candidate.LastPlayback>at)throw Invalid();
            previous=candidate.LastPlayback;
        }
        return new(stored.Count,expected.Count,proof.Lookups.Length,decisions.Count,
            ReceiptDigest(JsonSerializer.Serialize(new{version="mf-resume-history-v1",scope=scope.P,
                candidates=proof.Candidates,lookups=proof.Lookups.OrderBy(x=>x.Catalog).ThenBy(x=>x.Item),
                watched=proof.Watched.OrderBy(x=>x.Item)})));
    }
    internal static ResumeHistoryAudit VerifyResumeHistoryConsumption(SqliteConnection db,SqliteTransaction tx,
        Scope scope,ResumeHistoryProof proof,CancellationToken cancel)
    {
        var stored=new Dictionary<Guid,StoredResumeTitle>();
        using(var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain='watch-history' AND owner=$p ORDER BY record_key",("$p",scope.P)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(stored.Count>=PrivateDependencyInventory.Limit||!Guid.TryParseExact(r.GetString(0),"N",out var id)||id==Guid.Empty||
               !stored.TryAdd(id,proof.ReadStored(id,r.GetString(1))))
                throw new InvalidDataException("United durable resume history identity differs");
        }
        return VerifyResumeHistory(scope,proof,stored,cancel);
    }

    internal static HistoryPreferencesAudit VerifyHistoryPreferencesConsumption(SqliteConnection db,SqliteTransaction tx,
        Scope scope,JsonElement header,IEnumerable<string> rows,HistoryPreferencesInput input,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||!HeaderScope(header,scope))throw new InvalidDataException("History preferences scope mismatch");
        var expected=new Dictionary<Guid,PlaybackHistoryInput>();int records=0;
        using(var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain='watch-history' AND owner=$p ORDER BY record_key",("$p",scope.P)))
        using(var r=c.ExecuteReader())while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(++records>PrivateDependencyInventory.Limit||!Guid.TryParseExact(r.GetString(0),"N",out var id)||id==Guid.Empty)
                throw new InvalidDataException("Invalid stored history identity");
            var playback=input.ReadStoredHistory(id,r.GetString(1));
            if(playback is not null)expected.Add(id,playback);
        }
        if(expected.Count!=input.History.Count||expected.Any(x=>!input.History.TryGetValue(x.Key,out var value)||value!=x.Value))
            throw new InvalidDataException("United consumed history differs from stored source");
        int projected=0;var seen=new HashSet<Guid>();
        foreach(var json in rows)
        {
            cancel.ThrowIfCancellationRequested();using var doc=JsonDocument.Parse(json);var row=doc.RootElement;
            if(!Guid.TryParseExact(CText(row,"id"),"N",out var id)||id==Guid.Empty||!seen.Add(id)||seen.Count>FullProjectionCodec.MaxRows)
                throw new InvalidDataException("Invalid history projection identity");
            var h=CGet(row,"history");var rawType=CText(row,"nativeType");
            if(rawType is ("Movie" or "Series")&&expected.TryGetValue(id,out var entry))
            {
                if(h.ValueKind!=JsonValueKind.Object||CText(h,"id")!=id.ToString("N")||CText(h,"type")!=CText(row,"type")||
                   CText(h,"watchStatus")!=entry.State||
                   !CGet(h,"count").TryGetInt32(out var count)||count!=entry.Count||
                   !CGet(h,"round").TryGetInt32(out var round)||round!=entry.Round||
                   CGet(h,"malPending").ValueKind!=(entry.MalPending?JsonValueKind.True:JsonValueKind.False)||
                   (entry.MalStatus is null?CGet(h,"malStatus").ValueKind!=JsonValueKind.Null:
                       CGet(h,"malStatus").ValueKind!=JsonValueKind.String||CText(h,"malStatus")!=entry.MalStatus)||
                   CGet(h,"lastPlayed").ValueKind!=JsonValueKind.String||!CGet(h,"lastPlayed").TryGetDateTimeOffset(out var at)||at!=entry.LastPlayed)
                    throw new InvalidDataException("United projected history differs from stored source");
                projected++;
            }
            else if(h.ValueKind!=JsonValueKind.Undefined)
                throw new InvalidDataException("United projected history differs from stored source");
        }
        string? stored;
        using(var c=Command(db,tx,"SELECT json FROM source_records WHERE domain='home-preferences' AND owner=$p AND record_key='state'",("$p",scope.P)))
            stored=c.ExecuteScalar() as string;
        var preferences=input.ReadStoredPreferences(stored);var defs=CGet(preferences.Rules,"customCarousels");
        if(preferences.Rules.ValueKind!=JsonValueKind.Object||defs.ValueKind!=JsonValueKind.Array||
           preferences.UnsupportedDefinitions<0||input.CarouselRules.ValueKind!=JsonValueKind.Object||
           !JsonElement.DeepEquals(preferences.Rules,input.CarouselRules))
            throw new InvalidDataException("United consumed carousel preferences differ from stored source");
        if(!JsonElement.DeepEquals(preferences.Rules,CGet(header,"carouselRules")))
            throw new InvalidDataException("United projected carousel preferences differ from stored source");
        return new(records,expected.Count,projected,stored is null?0:1,defs.GetArrayLength(),preferences.UnsupportedDefinitions);
    }
    internal static RecommendationProjectionAudit VerifyRecommendationConsumption(SqliteConnection db,SqliteTransaction tx,
        Scope scope,JsonElement header,IEnumerable<JsonElement> rows,RecommendationProjectionInput input,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||!HeaderScope(header,scope))throw new InvalidDataException("Recommendation scope mismatch");
        var durable=new Dictionary<Guid,StoredRecommendationInput>();
        using(var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain='watch-history' AND owner=$p ORDER BY record_key",("$p",scope.P)))
        using(var r=c.ExecuteReader())
        {
            int records=0;
            while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(++records>PrivateDependencyInventory.Limit||!Guid.TryParseExact(r.GetString(0),"N",out var id)||id==Guid.Empty)
                    throw new InvalidDataException("Invalid stored recommendation identity");
                if(input.Frames.ContainsKey(id))durable.Add(id,input.ReadStored(id,r.GetString(1)));
            }
        }
        var resume=CGet(header,"resume");
        var visible=new HashSet<Guid>();var actual=new HashSet<Guid>();
        foreach(var kind in new[]{"items","hidden"})
        {
            var list=CGet(resume,kind);
            if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>FullProjectionCodec.MaxRows)
                throw new InvalidDataException("Invalid recommendation resume input");
            foreach(var entry in list.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                if(!Guid.TryParseExact(CText(entry,"catalog_id"),"N",out var id)||id==Guid.Empty||
                   CGet(entry,"next_up").ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
                   CGet(entry,"position_ticks").ValueKind!=JsonValueKind.Number||!CGet(entry,"position_ticks").TryGetInt64(out var pos)||pos<0)
                    throw new InvalidDataException("Invalid recommendation resume input");
                if(!CTrue(entry,"next_up")&&pos>0){actual.Add(id);if(kind=="items")visible.Add(id);}
            }
        }
        int summary=0,absent=0,legacy=0,resuming=0;var seen=new HashSet<Guid>();var roots=new HashSet<Guid>();var resumeRoots=new HashSet<Guid>();
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(CText(row,"id"),"N",out var id)||id==Guid.Empty||!seen.Add(id)||seen.Count>FullProjectionCodec.MaxRows)
                throw new InvalidDataException("Invalid recommendation projection identity");
            var frame=CGet(row,"watch");
            if(CText(row,"type") is "Movie" or "Series")resumeRoots.Add(id);
            if(CText(row,"nativeType") is not ("Movie" or "Series"))
            {
                if(frame.ValueKind!=JsonValueKind.Undefined)throw new InvalidDataException("United projected recommendation differs from source");
                continue;
            }
            roots.Add(id);
            if(!input.Frames.TryGetValue(id,out var source)||source.MalId is <=0||!source.Anime&&source.MalId.HasValue)
                throw new InvalidDataException("United consumed recommendation source missing");
            var stored=durable.GetValueOrDefault(id)??new(false,null);
            if(source.LegacyFallback)legacy++;
            else
            {
                if(stored.RequiresLegacy||stored.Summary!=source.History)
                    throw new InvalidDataException("United consumed recommendation history differs from stored source");
                if(stored.Summary is null)absent++;else summary++;
            }
            var fallback=CText(row,"watch_status");
            if(fallback is not ("unknown" or "unwatched" or "started" or "watched"))
                throw new InvalidDataException("Invalid recommendation native state");
            if(!source.Anime&&actual.Contains(id))fallback="started";
            var active=source.Anime?visible.Contains(id):actual.Contains(id);
            if(active)resuming++;
            var h=source.History;
            var localState=h?.Paused is "on_hold" or "dropped"?"started":
                h?.State is not null&&(!source.Anime||h.LocalActivity==true||h.State!="unwatched")?h.State:null;
            var expected=JsonSerializer.SerializeToElement(new{anime=source.Anime,malId=source.MalId,watchStatus=fallback,resuming=active,localState});
            if(!JsonElement.DeepEquals(expected,frame))throw new InvalidDataException("United projected recommendation differs from source");
        }
        if(!roots.SetEquals(input.Frames.Keys)||!actual.IsSubsetOf(resumeRoots))
            throw new InvalidDataException("United recommendation coverage differs from source");
        return new(roots.Count,summary,absent,legacy,resuming);
    }
    // Compare the archive maps actually used by facts and LocalWatch with
    // raw durable MAL entries. Missing score != a known zero score.
    private static bool ViewingArchiveMatches(SqliteConnection db,SqliteTransaction tx,Scope scope,int account,
        ViewingMalArchiveInput? archive,CancellationToken cancel)
    {
        if(account==0)return archive is null||archive.Account>0; // historical input remains unresolved
        if(archive is null||archive.Account!=account||!archive.Complete)return false;
        var domain="mal-archive:"+scope.P+":"+account.ToString(System.Globalization.CultureInfo.InvariantCulture);
        int records=0,scores=0;
        using var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain=$d AND owner=$p AND record_key<>'meta' ORDER BY record_key COLLATE BINARY",("$d",domain),("$p",scope.P));
        using var r=c.ExecuteReader();
        while(r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            int id=MalKey(r.GetString(0));using var doc=JsonDocument.Parse(r.GetString(1));var info=CGet(doc.RootElement,"list_status");
            var status=CGet(info,"status");if(status.ValueKind!=JsonValueKind.String)return false;
            int? Number(string field,int max=int.MaxValue)
            {
                var value=CGet(info,field);return value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out var n)&&n>=0&&n<=max?n:null;
            }
            var score=Number("score",10);
            if(score.HasValue){scores++;if(!archive.Scores.TryGetValue(id,out var actual)||actual!=score.Value)return false;}
            else if(archive.Scores.ContainsKey(id))return false;
            var state=status.GetString()??"";var rw=CTrue(info,"is_rewatching");var rewatched=Number("num_times_rewatched");
            var count=rewatched.HasValue?rewatched.Value+((rewatched.Value>0||state=="completed"||rw)?1:0):state=="completed"?1:rw?1:0;
            if(count<0||!archive.Progress.TryGetValue(id,out var progress)||progress!=new MalViewingProgress(count,Number("num_episodes_watched"),rw,state))return false;
            records++;
        }
        return records==archive.Progress.Count&&scores==archive.Scores.Count;
    }

    // The full facts and LocalWatch outputs have different precedence rules.
    // Recompute both from source-side records, not from either output object.
    // Reconciliation is a comparison, never a write/import/repair operation.
    private static bool? ViewingPendingFromStored(StoredViewingInput? source,MalViewingProgress remote)
    {
        var local=source?.Viewing;
        if(local is null||!local.Activity)return null;
        if(remote.Status=="not_in_list"&&(local.State!="unwatched"||local.Count>0)||
           local.Count>remote.Count||
           local.State=="watched"&&local.Count>=remote.Count&&remote.Status!="completed"&&!remote.Rewatching||
           local.State=="started"&&local.Count==0&&remote.Status=="plan_to_watch")return true;
        var partial=remote.Rewatching||remote.Status is "watching" or "on_hold" or "dropped";
        if(local.State=="unwatched"||local.Count<remote.Count)return false;
        if(remote.Episodes is int n&&(partial||local.Count==0||local.State=="watched")&&local.Watched>n)return true;
        return local.Count<=remote.Count&&source!.Entries.Any(e=>e.State=="watched"&&e.Count>remote.Count&&
            !(e.Season!=Guid.Empty&&e.Count==remote.Count+1&&e.Number>0&&remote.Episodes>=e.Number&&partial));
    }

    // The full set is derived from every durable history title, including
    // titles absent from this profile's current authorized media projection.
    // The producer cannot hide a discrepancy by dropping a candidate.
    internal static PendingCandidateAudit VerifyPendingCandidateCoverage(int linked,PendingProjectionInput pending,
        IReadOnlyCollection<Guid> stored,IReadOnlyDictionary<Guid,LocalWatchSource> authorized,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var actual=pending.HistoryCandidates;
        if(actual is null||actual.Count>PrivateDependencyInventory.Limit||stored.Count>PrivateDependencyInventory.Limit||
           actual.Any(x=>x==Guid.Empty)||stored.Any(x=>x==Guid.Empty)||
           actual.Count!=actual.Distinct().Count()||
           (linked>0?!actual.ToHashSet().SetEquals(stored):actual.Count!=0))
            throw new InvalidDataException("United pending MAL history candidate coverage differs");
        var eligible=new HashSet<Guid>();
        var candidates=actual.ToHashSet();
        foreach(var id in candidates)
        {
            cancel.ThrowIfCancellationRequested();
            if(!authorized.TryGetValue(id,out var local)||!local.Anime||local.Type is not ("Movie" or "Season"))continue;
            if(local.Type=="Season"&&(!candidates.Contains(local.Root)||!authorized.ContainsKey(local.Root)))continue;
            eligible.Add(id);
        }
        if(pending.Candidates.Count!=eligible.Count||!eligible.SetEquals(pending.Candidates.Select(c=>c.Id)))
            throw new InvalidDataException("United pending MAL eligible candidate coverage differs");
        foreach(var candidate in pending.Candidates)
        {
            cancel.ThrowIfCancellationRequested();
            var local=authorized[candidate.Id];
            if(candidate.Root!=local.Root||candidate.Type!=local.Type)
                throw new InvalidDataException("United pending MAL candidate identity differs");
            var mappings=local.Mappings.Where(m=>m.Target==candidate.Id&&m.Type==candidate.Type).ToArray();
            if(mappings.Length!=1||mappings[0].MalId!=candidate.MalId)
                throw new InvalidDataException("United pending MAL candidate mapping differs");
            if(candidate.Type=="Season")
            {
                var parent=authorized[candidate.Root];
                var siblings=parent.Mappings.Where(m=>m.Type=="Season").ToArray();
                if(!siblings.Any(m=>m.Target==candidate.Id&&m.MalId==candidate.MalId)||
                   candidate.Ambiguous!=(candidate.MalId is >0&&siblings.Count(m=>m.MalId==candidate.MalId)>1))
                    throw new InvalidDataException("United pending MAL sibling mapping differs");
            }
            else if(candidate.Ambiguous)throw new InvalidDataException("United pending MAL movie mapping differs");
        }
        return PendingCandidateFingerprint(linked,actual,pending.Candidates,cancel);
    }

    private static PendingCandidateAudit PendingCandidateFingerprint(int linked,IReadOnlyCollection<Guid> history,
        IReadOnlyCollection<PendingCandidateInput> candidates,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var ids=history.ToHashSet();var eligible=candidates.Select(x=>x.Id).ToHashSet();
        if(linked<0||history.Count>PrivateDependencyInventory.Limit||candidates.Count>FullProjectionCodec.MaxRows||
           ids.Contains(Guid.Empty)||ids.Count!=history.Count||eligible.Count!=candidates.Count||!eligible.IsSubsetOf(ids)||
           linked==0&&(ids.Count!=0||eligible.Count!=0)||
           candidates.Any(c=>c.Root==Guid.Empty||!ids.Contains(c.Root)||c.Type is not ("Movie" or "Season")||
               (c.Type=="Movie"&&(c.Root!=c.Id||c.Ambiguous))||(c.Type=="Season"&&c.Root==c.Id)))
            throw new InvalidDataException("United final pending MAL candidate coverage differs");
        return new(ids.Count,eligible.Count,ids.Count-eligible.Count,
            ReceiptDigest(JsonSerializer.Serialize(new{version="mf-pending-candidates-v1",linked=linked>0,
                history=ids.Order(),eligible=eligible.Order(),mappings=candidates.OrderBy(c=>c.Id)})));
    }

    private static string PendingUnknownFingerprint(IReadOnlyDictionary<Guid,int> unknown,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(unknown.Count>PendingReportLimit||unknown.Any(x=>x.Key==Guid.Empty||x.Value<=0))
            throw new InvalidDataException("United final pending MAL unknown coverage differs");
        return ReceiptDigest(JsonSerializer.Serialize(unknown.OrderBy(x=>x.Key).Select(x=>new{root=x.Key,count=x.Value})));
    }

    // Only preparation evidence. A fresh request-local traversal computes the
    // report and candidate/unknown fingerprints; no report copy is persisted.
    internal static PendingMalReplay CapturePendingReplay(Scope scope,int linked,PendingProjectionInput input,
        JsonElement output,CancellationToken cancel,MalArchiveConsumed? archive=null,
        Func<Guid,string,IReadOnlyCollection<Guid>>? readStoredCandidates=null)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.Server==Guid.Empty||scope.IsShared||input.HistoryCandidates is null||
           output.ValueKind!=JsonValueKind.Object||Encoding.UTF8.GetByteCount(output.GetRawText())>PendingReportBytes)
            throw new InvalidDataException("United final pending MAL replay differs");
        var coverage=PendingCandidateFingerprint(linked,input.HistoryCandidates,input.Candidates,cancel);
        var unknown=PendingUnknownFingerprint(input.UnknownByRoot,cancel);
        var items=CGet(output,"items");var count=CGet(output,"count");var missing=CGet(output,"unknown");var connected=CGet(output,"connected");
        if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>PendingReportLimit||
           count.ValueKind!=JsonValueKind.Number||!count.TryGetInt32(out int n)||n!=items.GetArrayLength()||
           missing.ValueKind!=JsonValueKind.Number||!missing.TryGetInt32(out int u)||u!=input.UnknownByRoot.Values.Sum(x=>(long)x)||
           (long)n+u>coverage.Eligible||connected.ValueKind!=(linked>0?JsonValueKind.True:JsonValueKind.False)||
           output.EnumerateObject().Count()!=4)
            throw new InvalidDataException("United final pending MAL replay differs");
        return new(scope,linked,new(coverage.Eligible,n,u,linked>0,ReceiptDigest(CanonicalFamilyRow(output,PendingReportBytes)),coverage,unknown),
            output.Clone(),new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,int>(input.UnknownByRoot.ToDictionary(x=>x.Key,x=>x.Value)),
            Array.AsReadOnly(input.HistoryCandidates.ToArray()),Array.AsReadOnly(input.Candidates.ToArray()),archive,readStoredCandidates);
    }

    internal static void VerifyRepeatedPendingProjection(Scope scope,PendingOutputAudit? audit,PendingMalReplay repeated,
        JsonElement header,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var account=CGet(header,"malAccount");var actual=CGet(header,"pendingMal");
        if(scope.Server==Guid.Empty||scope.IsShared||!HeaderScope(header,scope)||repeated.Scope!=scope||
           account.ValueKind!=JsonValueKind.Number||!account.TryGetInt32(out int linked)||linked!=repeated.Account||linked<0||
           audit is null||audit.Coverage is null||audit.UnknownFingerprint is null||audit!=repeated.Audit||
           PendingCandidateFingerprint(linked,repeated.HistoryCandidates,repeated.Candidates,cancel)!=audit.Coverage||
           PendingUnknownFingerprint(repeated.UnknownByRoot,cancel)!=audit.UnknownFingerprint||
           repeated.UnknownByRoot.Values.Sum(x=>(long)x)!=audit.Unknown||
           actual.ValueKind!=JsonValueKind.Object||repeated.Output.ValueKind!=JsonValueKind.Object||
           !JsonElement.DeepEquals(actual,repeated.Output)||
           ReceiptDigest(CanonicalFamilyRow(repeated.Output,PendingReportBytes))!=audit.Fingerprint)
            throw new InvalidDataException("United final pending MAL replay differs");
    }

    // Compare the replay's actual consumed MAL archive and actual history
    // candidate set to independently read storage. A matching report can
    // otherwise hide a stale archive if none of its changes affect output.
    internal static void VerifyPendingReplaySources(Scope scope,PendingMalReplay replay,MalArchiveObservation durable,
        IReadOnlyCollection<Guid> storedCandidates,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||scope.Server==Guid.Empty||replay.Scope!=scope||durable.Scope!=scope||
           durable.Account!=replay.Account||replay.Account<0||
           storedCandidates.Count>PrivateDependencyInventory.Limit||
           storedCandidates.Any(id=>id==Guid.Empty)||storedCandidates.Distinct().Count()!=storedCandidates.Count||
           !storedCandidates.ToHashSet().SetEquals(replay.HistoryCandidates)||
           (replay.Account==0?replay.Archive is not null||durable.Content is not null||durable.Records!=0||storedCandidates.Count!=0:
               replay.Archive is null||durable.Content is null||replay.Archive!=durable.Content||
               replay.Archive.Profile!=scope.Profile||replay.Archive.Account!=replay.Account||
               replay.Archive.Records!=durable.Records||!ReceiptHash(replay.Archive.Fingerprint)))
            throw new InvalidDataException("United final pending MAL replay source differs");
    }

    // One scoped proof produced only after replaying actual source data.
    // No additional native I/O or service locks under the SQLite transaction.
    internal static FinalOutputConsumption VerifyFinalOutputConsumption(SqliteConnection db,SqliteTransaction tx,
        PreparationSourceReceipt receipt,ResumeHistoryProof resumeHistory,NativeResumeReplayOutput resume,
        PendingMalReplay pending,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var scope=receipt.Scope;
        var history=VerifyResumeHistoryConsumption(db,tx,scope,resumeHistory,cancel);
        if(history!=receipt.Consumption?.ResumeHistory)
            throw new InvalidDataException("United final resume history replay differs");
        var archive=ObserveMalArchive(db,tx,scope,pending.Account,cancel)
            ??throw new InvalidDataException("United final pending MAL archive unavailable");
        if(pending.Account>0&&(receipt.Consumption is not { } consumed||archive.Content is not { } content||
            consumed.MalInputFingerprint!=content.Fingerprint||consumed.LinkedMalRecords!=archive.Records))
            throw new InvalidDataException("United final pending MAL archive differs from consumed source");
        var candidates=new HashSet<Guid>();
        if(pending.Account>0)
        {
            var read=pending.ReadStoredCandidates??throw new InvalidDataException("United final pending MAL history reader missing");
            int records=0;
            using var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain='watch-history' AND owner=$p ORDER BY record_key",("$p",scope.P));
            using var rows=c.ExecuteReader();
            while(rows.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(++records>PrivateDependencyInventory.Limit||!Guid.TryParseExact(rows.GetString(0),"N",out var id)||id==Guid.Empty)
                    throw new InvalidDataException("United final pending MAL history identity differs");
                foreach(var candidate in read(id,rows.GetString(1)))
                {
                    cancel.ThrowIfCancellationRequested();
                    if(candidate==Guid.Empty||!candidates.Add(candidate)||candidates.Count>PrivateDependencyInventory.Limit)
                        throw new InvalidDataException("United final pending MAL history identity differs");
                }
            }
        }
        VerifyPendingReplaySources(scope,pending,archive,candidates,cancel);
        VerifyPreparationProjectionShape(db,tx,receipt,cancel,resume,pending);
        return new(scope,receipt.Revision,history,pending.Audit);
    }

    // Recalculate the ordered pending report from the actual candidate
    // traversal, durable history and verified archive, including unknowns.
    // Candidate-set completeness / NFO identity still require separate proof.
    internal static PendingOutputAudit VerifyPendingOutput(Scope scope,int linked,JsonElement header,
        PendingProjectionInput pending,IReadOnlyDictionary<Guid,LocalWatchSource> authorized,
        IReadOnlyDictionary<Guid,StoredViewingInput> durable,ViewingMalArchiveInput? archive,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||!HeaderScope(header,scope)||pending.Candidates.Count>FullProjectionCodec.MaxRows||
           (linked<=0&&pending.Candidates.Count!=0))throw new InvalidDataException("United projected pending MAL differs from source");
        var unknown=new Dictionary<Guid,int>();var seen=new HashSet<Guid>();
        var output=new List<(string Title,Guid Id,object Row)>();
        void Unknown(Guid root)=>unknown[root]=unknown.GetValueOrDefault(root)+1;
        foreach(var c in pending.Candidates)
        {
            cancel.ThrowIfCancellationRequested();
            if(!seen.Add(c.Id)||!authorized.TryGetValue(c.Id,out var identity)||identity.Root!=c.Root||
               !identity.Anime||identity.Type!=c.Type||c.Type is not ("Movie" or "Season")||
               !authorized.ContainsKey(c.Root)||c.Ambiguous&&(c.Type!="Season"||c.MalId is not >0)||
               !identity.Mappings.Any(m=>m.Target==c.Id&&m.Type==c.Type&&m.MalId==c.MalId))
                throw new InvalidDataException("United pending MAL candidate differs from source");
            if(c.Type=="Season"&&(c.Ambiguous||c.MalId is not >0)){Unknown(c.Root);continue;}
            if(c.MalId is not >0)continue;
            var saved=durable.GetValueOrDefault(c.Id);var local=saved?.Viewing;
            if(local is null||!local.Activity)continue;
            MalViewingProgress? remote=null;
            if(archive?.Account==linked)
            {
                if(archive.Progress.TryGetValue(c.MalId.Value,out var cached))remote=cached;
                else if(archive.Complete)remote=new(0,null,false,"not_in_list");
            }
            if(remote is null){Unknown(c.Root);continue;}
            var reasons=PendingReasons(local,remote,saved!.Entries);
            if(reasons.Length==0)continue;
            output.Add((c.Title,c.Id,new{id=c.Id,scopeId=c.Id,type=c.Type,title=c.Title,malId=c.MalId.Value,
                local=new{state=local.State,count=local.Count,round=local.Round,watched=local.Watched,total=local.Total,localActivity=local.Activity,cycle=local.Cycle},
                remote=new{count=remote.Count,episodes=remote.Episodes,rewatching=remote.Rewatching,status=remote.Status},reasons}));
        }
        var actual=CGet(header,"pendingMal");
        var expected=JsonSerializer.SerializeToElement(new{items=output.OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase).ThenBy(x=>x.Id).Select(x=>x.Row).ToArray(),
            count=output.Count,unknown=unknown.Values.Sum(),connected=linked>0});
        if(!JsonElement.DeepEquals(actual,expected)||unknown.Count!=pending.UnknownByRoot.Count||
           unknown.Any(x=>pending.UnknownByRoot.GetValueOrDefault(x.Key)!=x.Value))
            throw new InvalidDataException("United projected pending MAL differs from source");
        return new(pending.Candidates.Count,output.Count,unknown.Values.Sum(),linked>0,ReceiptDigest(CanonicalFamilyRow(actual,PendingReportBytes)),
            UnknownFingerprint:PendingUnknownFingerprint(unknown,cancel));
    }
    internal static string[] PendingReasons(ViewingSummaryInput local,MalViewingProgress remote,IEnumerable<ViewingEntryInput> entries)
    {
        if(!local.Activity)return [];
        var reasons=new List<string>();
        if(remote.Status=="not_in_list"&&(local.State!="unwatched"||local.Count>0))reasons.Add("Brak wpisu w MAL");
        if(local.Count>remote.Count)reasons.Add(local.Count>1?"Ukończono ponowne oglądanie":"Ukończono oglądanie");
        if(local.State=="watched"&&local.Count>=remote.Count&&remote.Status!="completed"&&!remote.Rewatching)reasons.Add("Status ukończenia");
        if(local.State=="started"&&local.Count==0&&remote.Status=="plan_to_watch")reasons.Add("Rozpoczęto oglądanie");
        var partial=remote.Rewatching||remote.Status is "watching" or "on_hold" or "dropped";
        if(local.State!="unwatched"&&local.Count>=remote.Count)
        {
            if(remote.Episodes is int n&&(partial||local.Count==0||local.State=="watched")&&local.Watched>n)
                reasons.Add("Rozbieżność liczby odcinków");
            if(local.Count<=remote.Count&&!reasons.Contains("Rozbieżność liczby odcinków")&&
               entries.Any(e=>e.State=="watched"&&e.Count>remote.Count&&
                  !(e.Season!=Guid.Empty&&e.Count==remote.Count+1&&e.Number>0&&remote.Episodes>=e.Number&&partial)))
                reasons.Add(local.Count>0?"Postęp ponownego oglądania":"Rozbieżność liczby odcinków");
        }
        return reasons.Distinct().ToArray();
    }

    internal static ViewingProjectionAudit VerifyViewingConsumption(SqliteConnection db,SqliteTransaction tx,Scope scope,
        JsonElement header,IEnumerable<JsonElement> rows,ViewingProjectionInput input,int linked,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(scope.IsShared||!HeaderScope(header,scope)||!ViewingArchiveMatches(db,tx,scope,linked,input.Archive,cancel))
            throw new InvalidDataException("United consumed viewing archive differs from stored source");
        var rootScopes=new Dictionary<Guid,Dictionary<Guid,ViewingScopeInput>>();
        void AddScope(Guid root,Guid id,string type)
        {
            if(root==Guid.Empty||id==Guid.Empty||type is not ("Movie" or "Series" or "Season")||
               (type=="Season"?root==id:root!=id))throw new InvalidDataException("United viewing scope invalid");
            if(!rootScopes.TryGetValue(root,out var scopes))rootScopes[root]=scopes=new();
            if(scopes.TryGetValue(id,out var old)&&old.Type!=type)throw new InvalidDataException("United viewing scope invalid");
            scopes[id]=new(id,type);
        }
        foreach(var (id,local) in input.Local)
        {
            cancel.ThrowIfCancellationRequested();
            AddScope(local.Root,id,local.Type);
            foreach(var m in local.Mappings)AddScope(m.Type=="Season"?local.Root:m.Target,m.Target,m.Type);
        }
        var durable=new Dictionary<Guid,StoredViewingInput>();
        var storedCandidates=new HashSet<Guid>();
        using(var c=Command(db,tx,"SELECT record_key,json FROM source_records WHERE domain='watch-history' AND owner=$p ORDER BY record_key",("$p",scope.P)))
        using(var r=c.ExecuteReader())
        {
            int records=0;
            while(r.Read())
            {
                cancel.ThrowIfCancellationRequested();
                if(++records>PrivateDependencyInventory.Limit||!Guid.TryParseExact(r.GetString(0),"N",out var root)||root==Guid.Empty)
                    throw new InvalidDataException("Invalid stored viewing identity");
                if(linked>0&&input.Pending?.ReadStoredCandidates is { } readCandidates)
                    foreach(var id in readCandidates(root,r.GetString(1)))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if(id==Guid.Empty||!storedCandidates.Add(id)||storedCandidates.Count>PrivateDependencyInventory.Limit)
                            throw new InvalidDataException("United pending MAL durable candidate identity differs");
                    }
                if(!rootScopes.TryGetValue(root,out var scopes))continue;
                foreach(var (id,value) in input.ReadStored(root,r.GetString(1),scopes.Values))
                    if(!scopes.ContainsKey(id)||!durable.TryAdd(id,value))throw new InvalidDataException("United stored viewing scope invalid");
            }
        }
        var activeRoots=new HashSet<Guid>();var activeSeasons=new HashSet<(Guid,int)>();
        foreach(var kind in new[]{"items","hidden"})
        {
            var list=CGet(CGet(header,"resume"),kind);
            if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>FullProjectionCodec.MaxRows)
                throw new InvalidDataException("Invalid viewing resume input");
            foreach(var entry in list.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                if(!Guid.TryParseExact(CText(entry,"catalog_id"),"N",out var id)||id==Guid.Empty||
                   CGet(entry,"next_up").ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
                   CGet(entry,"position_ticks").ValueKind!=JsonValueKind.Number||!CGet(entry,"position_ticks").TryGetInt64(out var pos)||pos<0)
                    throw new InvalidDataException("Invalid viewing resume input");
                if(!CTrue(entry,"next_up")&&pos>0){activeRoots.Add(id);
                    var season=CGet(entry,"season");if(season.ValueKind==JsonValueKind.Number&&season.TryGetInt32(out var n))activeSeasons.Add((id,n));}
            }
        }
        static bool Match<T>(JsonElement obj,string key,T expected)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)&&JsonElement.DeepEquals(v,JsonSerializer.SerializeToElement(expected));
        static int? Int(JsonElement obj,string key){var v=CGet(obj,key);return v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out var n)?n:null;}
        var seen=new HashSet<Guid>();var media=new HashSet<Guid>();int withHistory=0,withSearch=0,mappings=0,comparisons=0,unknown=0,outside=0,overrides=0;
        foreach(var row in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(CText(row,"id"),"N",out var id)||id==Guid.Empty||!seen.Add(id)||seen.Count>FullProjectionCodec.MaxRows)
                throw new InvalidDataException("Invalid viewing projection identity");
            var type=CText(row,"nativeType");var facts=CGet(row,"facts");var watch=CGet(row,"localWatch");
            if(type is not ("Movie" or "Series" or "Season"))
            {
                if(facts.ValueKind!=JsonValueKind.Undefined||watch.ValueKind!=JsonValueKind.Undefined)
                    throw new InvalidDataException("United projected viewing coverage differs from source");
                continue;
            }
            media.Add(id);
            if(!input.Facts.TryGetValue(id,out var consumed)||!input.Local.TryGetValue(id,out var local)||local.Type!=type||
               (type=="Season"?CText(row,"parent_series_id")!=local.Root.ToString("N"):local.Root!=id))
                throw new InvalidDataException("United consumed viewing source missing");
            var saved=durable.GetValueOrDefault(id);var history=saved?.Viewing;var search=saved?.Search;
            if(history!=consumed.History||search!=local.History)throw new InvalidDataException("United consumed viewing history differs from stored source");
            if(history is not null)withHistory++;if(search is not null)withSearch++;
            var state=history?.State??CText(row,"watch_status");var remaining=Int(row,"remaining");var episodes=Int(row,"episode_count");
            int? completed=history?.Count??Int(row,"completed_count");int? cycle=history?.Cycle??Int(row,"cycle");
            if(history is not null&&type is ("Series" or "Season"))
            {
                episodes??=history.Total>0?history.Total:null;
                remaining=history.Total>0?Math.Max(0,history.Total-history.Watched):null;
            }
            else if(history is null&&state=="unwatched")completed=0;
            if(type=="Movie")remaining=null;
            string lastPlayed=CText(row,"last_played");var played=CGet(CGet(row,"history"),"lastPlayed");
            if(played.ValueKind==JsonValueKind.String&&played.TryGetDateTimeOffset(out var at))lastPlayed=at.ToString("O");
            var anime=CTrue(row,"anime");int? score=null;
            if(anime&&Int(row,"mal_id") is int mid&&mid>0&&input.Archive is { } archive)
            {
                if(archive.Scores.TryGetValue(mid,out var points))score=points;
                else if(archive.Complete&&!archive.Progress.ContainsKey(mid))score=0;
            }
            if(consumed.MalScore!=score)throw new InvalidDataException("United consumed viewing rating differs from source");
            bool sameFields=new[]{"id","type","title","year","parent_series_id","season_count","community_rating","duration_minutes","favorite"}
                .All(k=>facts.ValueKind==JsonValueKind.Object&&row.TryGetProperty(k,out var value)&&facts.TryGetProperty(k,out var f)&&JsonElement.DeepEquals(value,f));
            var ratingOk=anime?Match<double?>(facts,"rating",score is >0?score.Value:null)&&Match(facts,"rating_known",score.HasValue):
                JsonElement.DeepEquals(CGet(row,"rating"),CGet(facts,"rating"))&&JsonElement.DeepEquals(CGet(row,"rating_known"),CGet(facts,"rating_known"));
            if(!sameFields||!ratingOk||!Match(facts,"watch_status",state)||!Match(facts,"remaining",remaining)||!Match(facts,"episode_count",episodes)||
               !Match(facts,"completed_count",completed)||!Match(facts,"cycle",cycle)||!Match(facts,"last_played",lastPlayed))
                throw new InvalidDataException("United projected viewing facts differ from source");

            if((!local.Anime&&local.Mappings.Count!=0)||(local.Anime&&type!="Series"&&local.Mappings.Count!=1)||
               (local.Mappings.Any(m=>m.Type=="Series")&&local.Mappings.Count!=1)||
               local.Mappings.Select(x=>x.Target).Distinct().Count()!=local.Mappings.Count||
               local.Mappings.Any(m=>m.MalId is <=0||(type=="Series"?(m.Type is not ("Series" or "Season")||m.Type=="Series"&&m.Target!=id):m.Type!=type||m.Target!=id)))
                throw new InvalidDataException("United viewing MAL mapping invalid");
            mappings=checked(mappings+local.Mappings.Count);
            outside=checked(outside+local.Mappings.Count(m=>!input.Local.ContainsKey(m.Target)));
            var expectedRemotes=new Dictionary<Guid,MalViewingProgress>();
            if(input.Archive is { } used)
                foreach(var m in local.Mappings.Where(x=>x.MalId>0).GroupBy(x=>x.MalId!.Value).Where(g=>g.Count()==1).Select(g=>g.Single()))
                {
                    if(used.Progress.TryGetValue(m.MalId!.Value,out var remote))expectedRemotes.Add(m.Target,remote);
                    else if(used.Complete)expectedRemotes.Add(m.Target,new(0,null,false,"not_in_list"));
                }
            if(expectedRemotes.Count!=local.Comparisons.Count||local.Comparisons.Select(x=>x.Target).Distinct().Count()!=local.Comparisons.Count)
                throw new InvalidDataException("United consumed viewing comparisons differ from source");
            var remotes=new List<MalViewingProgress>();var pendingValues=new List<bool?>();
            foreach(var c in local.Comparisons)
            {
                if(!expectedRemotes.TryGetValue(c.Target,out var remote)||remote!=c.Remote||ViewingPendingFromStored(durable.GetValueOrDefault(c.Target),remote)!=c.Pending)
                    throw new InvalidDataException("United consumed viewing comparisons differ from source");
                remotes.Add(remote);pendingValues.Add(c.Pending);comparisons++;if(!c.Pending.HasValue)unknown++;
            }
            var native=search?.State??CText(row,"watch_status");
            var count=search?.Count??(native=="watched"||local.NativePlayed?1:0);
            state=search?.State??native;var paused=search?.Paused;var all=local.Mappings.Count>0&&remotes.Count==local.Mappings.Count;
            if(all)count=Math.Max(count,remotes.Min(x=>x.Count));
            if(search is null||!search.Activity)
            {
                var started=remotes.Any(x=>x.Rewatching||x.Status is "watching" or "on_hold" or "dropped"||x.Count>0||(x.Episodes??0)>0);
                if(all&&remotes.All(x=>x.Count>0&&x.Status=="completed"&&!x.Rewatching)){state="watched";paused=null;}
                else if(remotes.Any(x=>x.Rewatching)||state!="watched"&&started)state="started";
                if(state!="watched"&&remotes.Count>0)paused=remotes.Any(x=>x.Status=="dropped")?"dropped":remotes.Any(x=>x.Status=="on_hold")?"on_hold":null;
            }
            var pending=(search?.Pending??false)||(all&&count>remotes.Min(x=>x.Count));
            if(pendingValues.Any(x=>x==true))pending=true;
            else if(all&&pendingValues.All(x=>x.HasValue))pending=false;
            var round=search?.Round??0;
            if(round==0&&(activeRoots.Contains(id)||type=="Season"&&Int(row,"season_number") is int seasonNumber&&activeSeasons.Contains((local.Root,seasonNumber))))
            {if(state!="started")overrides++;state="started";}
            var expected=JsonSerializer.SerializeToElement(new{id=id.ToString("N"),type,watchStatus=state,count,round,positionTicks=0L,
                malPending=pending,malStatus=paused,nextItem=(string?)null,nextPosition=0L,rootId=local.Root.ToString("N")});
            if(!JsonElement.DeepEquals(expected,watch))throw new InvalidDataException("United projected local watch differs from source");
        }
        if(!media.SetEquals(input.Facts.Keys)||!media.SetEquals(input.Local.Keys))
            throw new InvalidDataException("United projected viewing coverage differs from source");
        var pendingAudit=input.Pending is null?null:VerifyPendingOutput(scope,linked,header,input.Pending,input.Local,durable,input.Archive,cancel);
        if(pendingAudit is not null&&input.Pending?.ReadStoredCandidates is not null)
            pendingAudit=pendingAudit with{Coverage=VerifyPendingCandidateCoverage(linked,input.Pending,storedCandidates,input.Local,cancel)};
        return new(media.Count,withHistory,withSearch,mappings,comparisons,unknown,outside,overrides,linked==0&&input.Archive is not null,pendingAudit);
    }

    // Same transaction as StageUnsealedReadIndices. No state/cursor mutation,
    // no actual checkpoint insertion and no authority to activate fast reads.
    internal static void WritePreparationReceipt(SqliteConnection db,SqliteTransaction tx,PreparationSourceReceipt receipt,
        CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        // A malformed proof or mismatched staged head is a hard failure,
        // never a retryable observation race. Only demonstrated generation
        // or guard loss may be retried by starting a NEW preparation.
        if(!ValidReceipt(receipt))throw new InvalidDataException("Preparation receipt invalid");
        if(!stillCurrent()||!JournalMatches(db,tx,receipt.Journal))
            throw new InvalidDataException("Preparation receipt superseded");
        if(!ReceiptHeadMatches(db,tx,receipt))
            throw new InvalidDataException("Preparation receipt head mismatch");
        Run(db,tx,PreparationReceiptDdl);
        var payload=JsonSerializer.Serialize(receipt);
        Run(db,tx,"INSERT INTO united_preparation_receipt(server,profile,revision,payload,payload_hash) VALUES($s,$p,$r,$json,$hash) ON CONFLICT(server,profile) DO UPDATE SET revision=excluded.revision,payload=excluded.payload,payload_hash=excluded.payload_hash",
            Args(receipt.Scope,("$r",receipt.Revision),("$json",payload),("$hash",ReceiptDigest(payload))));
        cancel.ThrowIfCancellationRequested();
        if(!stillCurrent()||!JournalMatches(db,tx,receipt.Journal))throw new InvalidDataException("Preparation receipt superseded");
    }
    // Diagnostic comparison only: current means the stored revision and both
    // journal states match, not that physical external sources are unchanged.
    internal PreparationSourceReceipt? ReadMatchingPreparationReceipt(Scope scope)
    {
        Validate(scope);if(scope.IsShared)return null;
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        return ReadMatchingPreparationReceipt(db,tx,scope);
    }
    internal static PreparationSourceReceipt? ReadMatchingPreparationReceipt(SqliteConnection db,SqliteTransaction tx,Scope scope)
    {
        using(var table=Command(db,tx,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='united_preparation_receipt'"))
            if(table.ExecuteScalar() is null)return null;
        string revision,payload,hash;
        using(var c=Command(db,tx,"SELECT revision,payload,payload_hash FROM united_preparation_receipt WHERE server=$s AND profile=$p AND length(CAST(payload AS BLOB))<=16384",Args(scope)))
        using(var r=c.ExecuteReader())
        {if(!r.Read())return null;revision=r.GetString(0);payload=r.GetString(1);hash=r.GetString(2);}
        if(hash!=ReceiptDigest(payload))return null;
        try
        {
            var receipt=JsonSerializer.Deserialize<PreparationSourceReceipt>(payload);
            return receipt is not null&&receipt.Scope==scope&&receipt.Revision==revision&&ValidReceipt(receipt)&&
                JournalMatches(db,tx,receipt.Journal)&&ReceiptHeadMatches(db,tx,receipt)?receipt:null;
        }
        catch(JsonException){return null;}
    }
}
