using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

// These are preparation receipts, not Domain checkpoints. A private profile
// traversal cannot establish a server-wide source snapshot or dependency
// coverage. No conversion to FullSourceObservation is provided here.
internal sealed record ProducerSourceObservation(Scope Scope,NativeListingEvidence Listing,NativeFamilyEvidence Family,
    NativeResumeEvidence Resume,ExternalCatalogEvidence External,string Policy);
internal sealed record PreparationJournalState(Scope Scope,State Private,State Shared);
internal enum PreparationSourceKind { History=1,Watchlist=2,Preferences=3,MalArchive=4,NativeListing=5,NativeFamily=6,NativeResume=7,Nfo=8,Language=9,Configuration=10,AccessPolicy=11 }
internal sealed record PreparationSourceDigest(PreparationSourceKind Kind,int Records,string Fingerprint);
internal sealed record PreparationSourceReceipt(int Version,Scope Scope,string Revision,int Rows,PreparationJournalState Journal,
    PreparationSourceDigest[] Sources);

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
          r.Sources.Select(s=>s.Kind).SequenceEqual(Enum.GetValues<PreparationSourceKind>());
    internal static PreparationSourceReceipt ComposePreparationReceipt(PreparationJournalState journal,string revision,int rows,
        OwnedSourceObservation owned,MalLinkObservation link,MalArchiveObservation mal,ProducerSourceObservation producer)
    {
        var scope=journal.Scope;
        if(owned.Scope!=scope||mal.Scope!=scope||producer.Scope!=scope||producer.Listing.Scope!=scope||
           producer.Family.Scope!=scope||producer.Resume.Scope!=scope||producer.External.Scope!=scope||link.Account!=mal.Account||
           owned.Domains.Count!=3||!owned.Domains.Select(d=>d.Domain).ToHashSet().SetEquals([Domain.History,Domain.Watchlist,Domain.Preferences]))
            throw new InvalidDataException("Preparation source scope or coverage mismatch");
        PreparationSourceDigest Owned(Domain domain,PreparationSourceKind kind)
        {
            var d=owned.Domains.Single(x=>x.Domain==domain);return new(kind,d.Records,d.Fingerprint);
        }
        var e=producer.External;
        // Hash normalized link identity with archive evidence, no username or
        // credentials enter the durable receipt.
        var digests=new[]{
            Owned(Domain.History,PreparationSourceKind.History),
            Owned(Domain.Watchlist,PreparationSourceKind.Watchlist),
            Owned(Domain.Preferences,PreparationSourceKind.Preferences),
            new PreparationSourceDigest(PreparationSourceKind.MalArchive,mal.Records,
                ReceiptDigest(JsonSerializer.Serialize(new{link.Account,link.Username,mal.Fingerprint}))),
            new(PreparationSourceKind.NativeListing,producer.Listing.Records,producer.Listing.Fingerprint),
            new(PreparationSourceKind.NativeFamily,producer.Family.Episodes,producer.Family.Fingerprint),
            new(PreparationSourceKind.NativeResume,checked(producer.Resume.ResumeRows+producer.Resume.FallbackRows+producer.Resume.NextUpRows+producer.Resume.HistoryCandidates),producer.Resume.Fingerprint),
            new(PreparationSourceKind.Nfo,e.Nfo.Candidates,e.Nfo.Fingerprint),
            new(PreparationSourceKind.Language,e.Language.Count,e.Language.Fingerprint),
            new(PreparationSourceKind.Configuration,1,e.Configuration.ToLowerInvariant()),
            new(PreparationSourceKind.AccessPolicy,1,producer.Policy.ToLowerInvariant())
        };
        if(!ReceiptHash(mal.Fingerprint)||link.Account<0||mal.Records<0||link.Account==0&&mal.Records!=0)
            throw new InvalidDataException("Invalid MAL preparation evidence");
        var receipt=new PreparationSourceReceipt(1,scope,revision,rows,journal,digests);
        if(!ValidReceipt(receipt))throw new InvalidDataException("Invalid preparation receipt");
        return receipt;
    }
    // Same transaction as StageUnsealedReadIndices. No state/cursor mutation,
    // no actual checkpoint insertion and no authority to activate fast reads.
    internal static void WritePreparationReceipt(SqliteConnection db,SqliteTransaction tx,PreparationSourceReceipt receipt,
        CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        if(!ValidReceipt(receipt)||!stillCurrent()||!JournalMatches(db,tx,receipt.Journal)||!ReceiptHeadMatches(db,tx,receipt))
            throw new InvalidDataException("Preparation receipt superseded or invalid");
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
    private static PreparationSourceReceipt? ReadMatchingPreparationReceipt(SqliteConnection db,SqliteTransaction tx,Scope scope)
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
