using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MisioFlix.United.Development;

internal sealed partial class EngineStore
{
    // Time alone changes derived views and the deadline, not authoritative
    // media/source data. Requires a valid previous seal, gap-free source
    // continuity and ONLY captured Carousel events. The trusted family reader
    // must supply complete committed families; exact returned rows are checked
    // against SQLite before acknowledgement. No live authorization here.
    internal ProjectionCommit CommitTimedProjection(Batch batch,JsonElement previous,
        ReadFamily committed,Func<DateTimeOffset> clock,CancellationToken cancel=default)
    {
        Validate(batch.Scope);ArgumentNullException.ThrowIfNull(clock);ArgumentNullException.ThrowIfNull(committed);
        cancel.ThrowIfCancellationRequested();var scope=batch.Scope;
        if(scope.IsShared||batch.Reconcile)return new(CommitResult.Ineligible);
        if(batch.Entries.Count==0||batch.Entries.Count!=batch.Base.Head-batch.Base.Cursor||
            batch.Entries.Where((x,i)=>x.Sequence!=batch.Base.Cursor+i+1||!Supported(scope,x.Change)||x.Change.Domain!=Domain.Carousel).Any())
            return new(CommitResult.Ineligible);
        ProjectionSeal? prior;
        using(var db=Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            if(!SameBatch(db,tx,batch))return new(CommitResult.Superseded);
            prior=ReadProjectionSeal(db,tx,scope,allowPending:true);
        }
        if(prior is null)return new(CommitResult.Ineligible);
        var now=clock();
        var calculated=CalculateTimedViews(batch,previous,committed,now,cancel);
        if(calculated.Status!=PlanStatus.Ready)return new(calculated.Status==PlanStatus.Superseded?CommitResult.Superseded:CommitResult.Ineligible);
        var timed=calculated.Patch!;
        // Use the existing storage codecs with an explicitly unchanged row
        // universe. The fake plan is private to this storage-only operation,
        // never passed to the source producer. Only due roots may be edited.
        var plan=new IncrementalPlan(batch,[],timed.Roots,[],true,[Domain.Carousel]);
        var rows=new FamilyRowPatch(plan,[],[],[],timed.Rows.Count,timed.Rows.Count,timed.Rows,timed.Rows);
        var membership=new ViewMembershipPatch(rows,timed.Edits,timed.Edits.Select(e=>e.Key).Distinct(StringComparer.Ordinal).ToArray(),
            timed.NextCheck,timed.Roots.Count,timed.Temporal.Edits);
        var draft=new CoreHeaderDraft(plan,HeaderBaseHash(previous),CanonicalFamilyRow(previous,CoreHeaderLimit),true,[],prior.PendingUnknowns);
        // The derivative checkpoint is a fingerprint of the temporal
        // transition, not a claim that external source data were reread.
        var temporalCheckpoint=new Checkpoint(Domain.Carousel,ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{
            previous=prior.Checkpoints.Single(c=>c.Domain==Domain.Carousel).Fingerprint,
            prior.Revision,timed.PreviousCheck,timed.NextCheck,at=now.ToUnixTimeMilliseconds(),membership=timed.Edits,deadlines=timed.Temporal.Edits})));
        var checkpoints=prior.Checkpoints.Select(c=>c.Domain==Domain.Carousel?temporalCheckpoint:c).OrderBy(c=>c.Domain).ToArray();
        var prepared=new Prepared([new(DeltaKind.View,CarouselTimeAddress.View)],[temporalCheckpoint],Temporal:timed.Temporal);
        HeaderWriteResult? written=null;RankDelta? rankDelta=null;
        void CheckClock()
        {
            cancel.ThrowIfCancellationRequested();var latest=clock();
            if(latest<now||(timed.NextCheck is long next&&next<=latest.ToUnixTimeMilliseconds()))
                throw new InvalidDataException("Temporal boundary crossed during timed commit");
        }
        var result=Commit(batch,prepared,(db,tx)=>{
            CheckClock();
            var current=ReadProjectionSeal(db,tx,scope,allowPending:true);
            if(current is null||JsonSerializer.Serialize(current)!=JsonSerializer.Serialize(prior))
                throw new InvalidDataException("Previous projection seal changed");
            var baseline=CaptureHeaderWriteBase(db,tx,draft,previous,cancel);
            if(baseline.Revision!=prior.Revision)throw new InvalidDataException("Timed baseline mismatch");
            var next=NextHeaderDeadline(db,tx,scope,timed.Temporal.Edits,now,cancel);
            if(next!=timed.NextCheck)throw new InvalidDataException("Timed deadline mismatch");
            // Checks exact committed row JSON and hashes, no row writes.
            var unchanged=ApplyFamilyRows(db,tx,rows,cancel);
            if(unchanged is not {Upserts:0,Removed:0,CountDelta:0})throw new InvalidDataException("Time event cannot change rows");
            var stored=ApplyStoredViews(db,tx,membership,CText(previous,"carouselIndexHash"),cancel);
            rankDelta=RankChanges(baseline.Revision,previous,rows,stored,[]);
            var final=JsonNode.Parse(baseline.FullHeader)!.AsObject();
            final["carouselIndexHash"]=stored.Manifest;
            final.Remove("carouselNextCheck");
            if(next.HasValue)final["carouselNextCheck"]=next.Value;
            var full=HeaderCanonical(final);
            var partition=PartitionHeader(JsonSerializer.SerializeToElement(final));
            var revision=RevisionFromHashes(db,tx,scope,full,baseline.Count,cancel);
            if(revision==baseline.Revision)throw new InvalidDataException("Time event did not advance header");
            if(Run(db,tx,"UPDATE profiles SET revision=$new,header_json=$header WHERE server=$s AND profile=$p AND revision=$old AND header_json=$base AND row_count=$count",
                Args(scope,("$new",revision),("$header",partition.Core),("$old",baseline.Revision),("$base",baseline.Core),("$count",baseline.Count)))!=1)
                throw new InvalidDataException("Timed header compare-and-swap failed");
            written=new(revision,full,baseline.Count,next,0);
        },(db,tx)=>{
            if(written is null)throw new InvalidDataException("Missing timed result");
            CheckClock();SealProjection(db,tx,batch,written,checkpoints,prior.PendingUnknowns,rankDelta);CheckClock();
        });
        return new(result,result==CommitResult.Committed?written:null);
    }
}
