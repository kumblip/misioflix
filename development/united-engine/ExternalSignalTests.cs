using Microsoft.Data.Sqlite;
namespace MisioFlix.United.Development;
internal static class ExternalSignalTests
{
    internal static void Run(string directory)
    {
        var path=Path.Combine(directory,"external-signals.db");
        var store=new EngineStore(path,3);
        var server=Guid.NewGuid();var a=new Scope(server,Guid.NewGuid());var b=new Scope(server,Guid.NewGuid());var other=new Scope(Guid.NewGuid(),Guid.NewGuid());
        var root=Guid.NewGuid();var checkpoints=Enum.GetValues<Domain>().Select(d=>new Checkpoint(d,new string('a',64))).ToArray();
        void Check(bool yes,string label){if(!yes)throw new Exception("External signals: "+label);Console.WriteLine("PASS external: "+label);}
        void Reconcile(Scope s)
        {
            var batch=store.Capture(s,true)??throw new Exception("Missing batch");
            Delta[] delta=batch.Base.Prepared?[]:[new(DeltaKind.Reset,root)];
            Check(store.Commit(batch,new Prepared(delta,checkpoints),(db,tx)=>{})==CommitResult.Committed,"setup reconciliation");
        }
        void All(){Reconcile(a.Shared);Reconcile(a);Reconcile(b);}
        void Sql(string sql){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        store.Initialize();store.Register(a);store.Register(b);store.Register(other);Reconcile(other.Shared);Reconcile(other);
        var otherBefore=store.GetState(other);var ingress=new EventIngress(store,server);
        var config=new ConfigurationObservation(ingress);var clock=new CarouselClockObservation(ingress);
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);long boundary=now.ToUnixTimeMilliseconds();
        Check(config.Observe("config-a"u8)==IngressResult.Offline&&clock.Observe(now)==IngressResult.Offline,"offline never acknowledges");
        ingress.Start();All();
        Check(config.Observe("config-a"u8)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"first configuration observation requires reconciliation");
        All();var a0=store.GetState(a);var b0=store.GetState(b);
        Check(config.Observe("config-a"u8)==IngressResult.Unchanged&&store.GetState(a)==a0,"unchanged configuration no-op");
        Check(config.Observe("config-b"u8)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"changed configuration durable barrier");
        All();
        Check(ingress.LanguageIndexChanged()==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"unknown language dependency shared barrier");
        All();a0=store.GetState(a);b0=store.GetState(b);
        Check(clock.Observe(now)==IngressResult.Unchanged,"first clock observation");
        Check(ingress.CarouselDue(a.Profile,a0,boundary,now.AddMilliseconds(-1))==IngressResult.Unchanged&&store.GetState(a)==a0,"not yet due");
        Check(ingress.CarouselDue(a.Profile,a0,boundary,now)==IngressResult.Recorded,"exact boundary due");
        var batch=store.Capture(a)!;
        Check(batch.Entries.Count==1&&batch.Entries[0].Change.Domain==Domain.Carousel&&batch.Entries[0].Change.Root==CarouselTimeAddress.View&&
            batch.Entries[0].Change.SourceId==CarouselTimeAddress.View,"typed view event not a media ID");
        Check(store.GetState(b)==b0&&store.GetState(other)==otherBefore,"temporal event profile isolation");
        Check(ingress.CarouselDue(a.Profile,a0,boundary,now)==IngressResult.Superseded&&store.GetState(a).Head==a0.Head+1,"same deadline cannot append twice");
        Check(store.Commit(batch,new Prepared([new(DeltaKind.View,CarouselTimeAddress.View)],checkpoints),(db,tx)=>{})==CommitResult.Committed,"view revision commit");
        Check(ingress.CarouselDue(a.Profile,a0,boundary,now)==IngressResult.Superseded,"stale snapshot deadline rejected after commit");
        var current=store.GetState(a);
        Check(ingress.Library(new ItemAddress(ItemAddressKind.Movie,root,Guid.Empty))==IngressResult.Recorded&&
            ingress.CarouselDue(a.Profile,current,boundary,now)==IngressResult.Superseded,"shared pending work blocks old view event");
        All();
        Check(clock.Observe(now.AddHours(1))==IngressResult.Unchanged,"forward clock");
        Check(clock.Observe(now)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"backward clock invalidates expired views");
        All();current=store.GetState(a);
        Sql("DELETE FROM united_source_checkpoint WHERE server='"+server.ToString("N")+"' AND scope='"+a.P+"' AND domain=7;");
        Check(ingress.CarouselDue(a.Profile,current,boundary,now)==IngressResult.Gap&&store.GetState(a).Gap&&!store.GetState(b).Gap,"missing private checkpoint blocks temporal publication");
        Reconcile(a);current=store.GetState(a);
        Sql("DELETE FROM united_source_checkpoint WHERE server='"+server.ToString("N")+"' AND scope='"+a.Shared.P+"' AND domain=7;");
        Check(ingress.CarouselDue(a.Profile,current,boundary,now)==IngressResult.Gap&&store.GetState(a).Gap&&store.GetState(b).Gap,"missing shared checkpoint invalidates server");
        All();
        var before=store.GetState(a);
        Sql("CREATE TRIGGER reject_time BEFORE INSERT ON united_change_log BEGIN SELECT RAISE(ABORT,'test fault'); END;");
        Check(ingress.CarouselDue(a.Profile,before,boundary,now)==IngressResult.Faulted&&store.GetState(a).Head==before.Head&&store.GetState(a).Gap&&store.GetState(b).Gap,"failed time journal not acknowledged");
        Sql("DROP TRIGGER reject_time;");
        Check(config.Observe("config-b"u8)==IngressResult.Faulted&&clock.Observe(now)==IngressResult.Faulted,"unchanged observations cannot hide ingress failure");
        ingress.Stop();
        Check(store.GetState(other)==otherBefore,"server isolation");
        Console.WriteLine("All C# external signal tests passed.");
    }
}
