using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class SharedMetadataTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"shared-metadata.db");var store=new EngineStore(path,32);
        var a=new Scope(Guid.NewGuid(),Guid.NewGuid());var b=new Scope(a.Server,Guid.NewGuid());var other=new Scope(Guid.NewGuid(),Guid.NewGuid());
        var first=Guid.NewGuid();var second=Guid.NewGuid();var third=Guid.NewGuid();var child=Guid.NewGuid();var movie=Guid.NewGuid();
        var cps=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        var hash=new string('b',64);
        void Check(bool yes,string label){if(!yes)throw new Exception("Shared metadata: "+label);Console.WriteLine("PASS shared metadata: "+label);}
        void Sql(string sql){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        long Scalar(string sql){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
        void Reconcile(Scope s,IReadOnlyList<DependencyEdit>? deps=null)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing reconcile batch");
            Check(store.Commit(batch,new Prepared([new(DeltaKind.Reset,first)],cps,Dependencies:deps),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        Batch Signal(Guid root,Guid source)
        {
            Check(store.Append(a.Shared,new(Guid.NewGuid(),Domain.Metadata,EventKind.Invalidate,root,source))==AppendResult.Added,"shared signal");
            return store.Capture(a.Shared)!;
        }
        store.Initialize();store.Register(a);store.Register(b);store.Register(other);
        Reconcile(a.Shared,[new(DependencyKind.Family,child,first,false)]);Reconcile(a);Reconcile(b);Reconcile(other.Shared);Reconcile(other);
        var a0=store.GetState(a);var b0=store.GetState(b);var other0=store.GetState(other);
        var batchA=Signal(second,child);
        Check(store.Append(a.Shared,new(Guid.NewGuid(),Domain.Metadata,EventKind.Invalidate,second,child))==AppendResult.Added,"repeat notification");
        batchA=store.Capture(a.Shared)!;
        Check(store.ReadSharedChanges(a).Status==PlanStatus.Reconcile,"pending shared work blocks replay");
        int calls=0;
        SharedMetadataObservation Observe(Guid server,Guid source,IReadOnlyList<Guid> hints,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();calls++;
            Check(server==a.Server&&source==child&&hints.SequenceEqual([second]),"exact shared source, no profile");
            return new([second],hash);
        }
        Sql("CREATE TRIGGER reject_receipt BEFORE INSERT ON united_shared_receipt BEGIN SELECT RAISE(ABORT,'receipt fault'); END;");
        bool failed=false;try{store.CommitSharedMetadata(batchA,Observe,hash);}catch(SqliteException){failed=true;}
        Check(failed&&store.GetState(a.Shared)==batchA.Base&&store.GetState(a)==a0&&
            Scalar("SELECT count(*) FROM united_shared_receipt")==0,"receipt fault rolls back checkpoint, generation and cursor");
        Sql("DROP TRIGGER reject_receipt;");
        calls=0;
        Check(store.CommitSharedMetadata(batchA,Observe,hash)==CommitResult.Committed&&calls==1,"repeat events read source once");
        var firstReplay=store.ReadSharedChanges(a);
        Check(firstReplay.Status==PlanStatus.Ready&&firstReplay.Roots.ToHashSet().SetEquals([first,second]),"move invalidates old and new family");
        Check(store.GetState(a)==a0&&store.GetState(b)==b0&&store.GetState(other)==other0,"no private advancement or cross-server change");
        Check(store.Capture(a)==null,"normal private path remains blocked until rebase");
        Check(store.ReadSharedChanges(other).Status==PlanStatus.Ready&&store.ReadSharedChanges(other).Roots.Count==0,"other server sees no roots");
        Check(store.CommitSharedMetadata(batchA,Observe,hash)==CommitResult.Superseded,"stale shared batch rejected");
        Check(Scalar("SELECT count(*) FROM united_dependency WHERE server='"+a.S+"' AND scope='"+a.Shared.P+"' AND source_id='"+child.ToString("N")+"' AND dependent_id='"+first.ToString("N")+"'")==0,"old dependency removed");
        Check(Scalar("SELECT count(*) FROM united_dependency WHERE server='"+a.S+"' AND scope='"+a.Shared.P+"' AND source_id='"+child.ToString("N")+"' AND dependent_id='"+second.ToString("N")+"'")==1,"new dependency stored");
        // Advance only a, leaving b on older shared generation.
        Reconcile(a);
        batchA=Signal(second,child);
        Check(store.CommitSharedMetadata(batchA,(s,id,h,c)=>new([],null),hash)==CommitResult.Committed,"removed source keeps old family invalidation");
        batchA=Signal(third,movie);
        Check(store.CommitSharedMetadata(batchA,(s,id,h,c)=>new([third],hash),hash)==CommitResult.Committed,"new source");
        Check(store.ReadSharedChanges(a).Roots.ToHashSet().SetEquals([second,third])&&store.ReadSharedChanges(b).Roots.ToHashSet().SetEquals([first,second,third]),"per-profile generation ranges deduplicate roots");
        var reopened=new EngineStore(path,32);reopened.Initialize();
        Check(reopened.ReadSharedChanges(b).Roots.ToHashSet().SetEquals([first,second,third]),"replay survives reopening");
        // Missing ordinal or receipt must never be treated as an empty delta.
        var g=firstReplay.Shared.Generation;
        Sql("DELETE FROM united_revision_log WHERE server='"+a.S+"' AND scope='"+a.Shared.P+"' AND generation="+g+" AND ordinal=1");
        Check(store.ReadSharedChanges(b).Status==PlanStatus.Reconcile&&store.ReadSharedChanges(a).Status==PlanStatus.Ready,"partial generation refused only for affected range");
        Reconcile(b);
        batchA=Signal(third,movie);
        Check(store.CommitSharedMetadata(batchA,(s,id,h,c)=>new([third],hash),hash)==CommitResult.Committed,"unchanged source still invalidates conservatively");
        var latest=store.GetState(a.Shared).Generation;
        Sql("DELETE FROM united_shared_receipt WHERE server='"+a.S+"' AND generation="+latest);
        Check(store.ReadSharedChanges(b).Status==PlanStatus.Reconcile,"missing receipt refused");
        Reconcile(a);Reconcile(b);
        batchA=Signal(third,movie);
        Check(store.Commit(batchA,new Prepared([], [new(Domain.Metadata,hash)]),(db,tx)=>{})==CommitResult.Committed,"generic shared no-delta write");
        Check(store.GetState(a).Gap&&store.GetState(b).Gap&&store.GetState(other)==other0,"unreplayable same-generation commit gaps private scopes");
        Reconcile(a);Reconcile(b);
        Reconcile(a.Shared);
        Check(store.ReadSharedChanges(a).Status==PlanStatus.Reconcile&&store.ReadSharedChanges(b).Status==PlanStatus.Reconcile,"shared reset cannot be replayed as local update");
        Reconcile(a);Reconcile(b);
        batchA=Signal(first,child);
        Check(store.CommitSharedMetadata(batchA,(s,id,h,c)=>null,hash)==CommitResult.Ineligible&&store.GetState(a.Shared).Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"unknown mapping marks server gap");
        Check(store.GetState(other)==other0,"other server remains isolated");
        Console.WriteLine("All C# shared metadata tests passed.");
    }
}
