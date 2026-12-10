"""Exercise the exact SQL used by the experimental C# module, not a C# execution."""
import re, sqlite3, tempfile, unittest, time, subprocess, sys
from pathlib import Path

src=Path(__file__).with_name('EngineSql.cs').read_text()
SQL={m[1]:m[2] if m[2] is not None else m[3] for m in re.finditer(r'internal const string (\w+) = (?:(?:"""\n(.*?)\n""")|"([^"\n]*)");',src,re.S)}
S='a'*32; P='b'*32; Q='c'*32; H='d'*64; R='e'*32

class Storage(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory();self.path=Path(self.tmp.name)/'test.db';self.db=self.open()
        self.db.executescript('PRAGMA user_version=1; CREATE TABLE source_records(id TEXT PRIMARY KEY,value TEXT); INSERT INTO source_records VALUES("history","keep"); CREATE TABLE test_projection(scope TEXT PRIMARY KEY,value TEXT);')
        self.db.executescript('BEGIN IMMEDIATE;'+SQL['Schema']+'COMMIT;');self.ensure();self.ensure(p=Q);self.ensure(s='f'*32)
    def tearDown(self):self.db.close();self.tmp.cleanup()
    def open(self):
        d=sqlite3.connect(self.path,isolation_level=None);d.execute('PRAGMA foreign_keys=ON');d.execute('PRAGMA synchronous=FULL');return d
    def runsql(self,name,s=S,p=P,**kw):return self.db.execute(SQL[name],dict(s=s,p=p,**kw))
    def ensure(self,**kw):self.runsql('Ensure',**kw)
    def state(self,**kw):return self.runsql('State',**kw).fetchone()
    def append(self,seq,**kw):
        self.runsql('Append',seq=seq,id=f'{seq:032x}',domain=3,kind=1,root=R,source=R,**kw);self.runsql('AdvanceHead',**kw)
    def commitstate(self,generation,**kw):
        st=self.state(**kw);return self.runsql('CommitState',generation=generation,cursor=st[2],shared=0,serial=st[1],base=st[0],head=st[2],**kw)
    def prepared(self):self.commitstate(1)
    def test_schema_idempotent_preserves_version(self):
        self.db.executescript('BEGIN;'+SQL['Schema']+'COMMIT;');self.assertEqual(self.db.execute('PRAGMA user_version').fetchone()[0],1);self.assertEqual(self.state()[4:7],(1,1,0))
    def test_interrupted_migration(self):
        self.db.execute('BEGIN');self.db.execute('CREATE TABLE temp_migration(x)');self.db.execute('ROLLBACK');self.assertIsNone(self.db.execute("SELECT 1 FROM sqlite_master WHERE name='temp_migration'").fetchone())
        other=sqlite3.connect(':memory:',isolation_level=None)
        other.executescript('BEGIN;'+SQL['Schema']);other.rollback();self.assertEqual(other.execute("SELECT count(*) FROM sqlite_master WHERE name LIKE 'united_%'").fetchone()[0],0);other.close()
    def test_event_unique_and_scope(self):
        self.append(1);self.append(1,p=Q);self.append(1,s='f'*32)
        with self.assertRaises(sqlite3.IntegrityError):self.runsql('Append',seq=2,id=f'{1:032x}',domain=3,kind=1,root=R,source=R)
        self.assertEqual(self.state()[2],1);self.assertEqual(len(self.runsql('Pending',cursor=0,limit=2).fetchall()),1)
    def test_atomic_rollback_and_reopen(self):
        self.prepared();self.append(1);self.db.execute('BEGIN IMMEDIATE');self.db.execute('INSERT INTO test_projection VALUES(?,?)',(P,'new'));self.runsql('Checkpoint',domain=3,seq=1,hash=H);self.runsql('Revision',generation=2,ordinal=0,kind=1,id=R);self.commitstate(2);self.db.close();self.db=self.open()
        self.assertEqual(self.state()[0:4],(1,2,1,0));self.assertEqual(self.db.execute('SELECT count(*) FROM test_projection').fetchone()[0],0);self.assertEqual(self.db.execute('SELECT count(*) FROM united_source_checkpoint').fetchone()[0],0)
        self.db.execute('BEGIN IMMEDIATE');self.db.execute('INSERT INTO test_projection VALUES(?,?)',(P,'new'));self.runsql('Checkpoint',domain=3,seq=1,hash=H);self.runsql('Revision',generation=2,ordinal=0,kind=1,id=R);self.commitstate(2);self.db.commit();self.db.close();self.db=self.open()
        self.assertEqual(self.state()[0:4],(2,3,1,1));self.assertEqual(self.db.execute('SELECT count(*) FROM united_revision_log').fetchone()[0],1)
    def test_compare_and_swap_after_other_connection(self):
        self.prepared();old=self.state();d=self.open();d.execute('BEGIN IMMEDIATE');d.execute(SQL['Append'],dict(s=S,p=P,seq=1,id='1'*32,domain=3,kind=1,root=R,source=R));d.execute(SQL['AdvanceHead'],dict(s=S,p=P));d.commit();d.close()
        self.assertEqual(self.runsql('CommitState',generation=2,cursor=old[2],shared=0,serial=old[1],base=old[0],head=old[2]).rowcount,0)
    def test_gap_and_noop_checkpoint(self):
        self.prepared();self.append(1);self.runsql('Gap',reason=3);self.assertEqual(self.state()[4:6],(1,3));self.assertEqual(self.state()[3],0)
        self.db.execute('BEGIN');self.runsql('Checkpoint',domain=3,seq=1,hash=H);self.commitstate(1);self.db.commit();self.assertEqual(self.state()[0:4],(1,4,1,1));self.assertEqual(self.state()[4:7],(0,0,1))
    def test_indices_and_reset_preserve_sources(self):
        self.prepared();self.runsql('PutFingerprint',domain=3,id=R,root=R,hash=H);self.runsql('PutDependency',kind=1,id=R,target=R);self.runsql('PutFingerprint',p=Q,domain=3,id=R,root=R,hash=H)
        self.db.execute('BEGIN');self.runsql('Invalidate');[self.runsql(n) for n in ('ClearCheckpoints','ClearFingerprints','ClearDependencies')];self.db.commit()
        self.assertEqual(self.state()[4:7],(1,6,0));self.assertEqual(self.db.execute('SELECT count(*) FROM united_source_fingerprint').fetchone()[0],1);self.assertEqual(self.db.execute('SELECT value FROM source_records').fetchone()[0],'keep')
    def test_sqlite_full_rollback(self):
        self.prepared();self.append(1);self.db.execute('CREATE TABLE filler(blob BLOB)');pages=self.db.execute('PRAGMA page_count').fetchone()[0];self.db.execute(f'PRAGMA max_page_count={pages+2}');before=self.state()
        self.db.execute('BEGIN IMMEDIATE');self.commitstate(2)
        with self.assertRaises(sqlite3.OperationalError) as err:self.db.execute('INSERT INTO filler VALUES(zeroblob(1048576))')
        self.assertEqual(err.exception.sqlite_errorcode,sqlite3.SQLITE_FULL)
        if self.db.in_transaction:self.db.rollback()
        self.assertEqual(self.state(),before)
    def test_retention_and_scale(self):
        self.prepared();self.db.execute('BEGIN');self.db.executemany(SQL['Append'],[dict(s=S,p=P,seq=i,id=f'{i:032x}',domain=3,kind=1,root=f'{i:032x}',source=f'{i:032x}') for i in range(1,50001)]);self.db.execute('UPDATE united_engine_state SET head=50000,cursor=49999 WHERE server=? AND scope=?',(S,P));self.db.commit()
        # One pending entry lookup should use a B-tree range rather than walk the journal.
        args=dict(s=S,p=P,cursor=49999,limit=10);plan=self.db.execute('EXPLAIN QUERY PLAN '+SQL['Pending'],args).fetchall();self.assertIn('SEARCH',str(plan));self.assertIn('sequence>?',str(plan));steps=0
        def progress():
            nonlocal steps;steps+=1;return 0
        self.db.set_progress_handler(progress,1);t=time.perf_counter();rows=self.db.execute(SQL['Pending'],args).fetchall();elapsed=(time.perf_counter()-t)*1000;self.db.set_progress_handler(None,0)
        self.assertEqual(len(rows),1);self.assertLess(steps,100);print(f'50k journal: {steps} SQLite VM steps, {elapsed:.3f} ms (synthetic host)')
        self.runsql('PruneEvents',cut=48975);self.assertEqual(self.runsql('Pending',cursor=49999,limit=10).fetchone()[0],50000)
    def test_restart_barrier_all_profiles_one_server(self):
        shared='0'*32;other='f'*32;self.ensure(p=shared)
        for p in (P,Q,shared):self.commitstate(1,p=p)
        self.commitstate(1,s=other);before_other=self.state(s=other)
        before={p:self.state(p=p) for p in (P,Q,shared)}
        self.db.execute('BEGIN IMMEDIATE');self.runsql('RestartServer');self.db.rollback()
        self.assertEqual({p:self.state(p=p) for p in before},before)
        self.db.execute('BEGIN IMMEDIATE');self.assertEqual(self.runsql('RestartServer').rowcount,3);self.db.commit()
        self.db.close();self.db=self.open()
        for p,old in before.items():
            st=self.state(p=p);self.assertEqual(st[0],old[0]);self.assertEqual(st[1],old[1]+1);self.assertEqual(st[2:4],old[2:4]);self.assertEqual(st[4:7],(1,2,1))
        self.assertEqual(self.state(s=other),before_other)
        self.ensure(p='9'*32);self.assertEqual(self.state(p='9'*32)[4:7],(1,1,0))
    def test_source_identity_and_server_gap(self):
        shared='0'*32;self.ensure(p=shared)
        self.commitstate(1,p=shared);self.prepared();self.commitstate(1,p=Q)
        before_other=self.state(s='f'*32)
        self.runsql('Append',p=shared,seq=1,id='1'*32,domain=1,kind=3,root=R,source='9'*32)
        self.runsql('AdvanceHead',p=shared)
        self.assertEqual(self.runsql('Pending',p=shared,cursor=0,limit=1).fetchone()[4:],(R,'9'*32))
        self.assertEqual(self.runsql('Existing',p=shared,id='1'*32).fetchone(),(1,3,R,'9'*32))
        self.db.execute('BEGIN IMMEDIATE');self.runsql('ServerGap',reason=4);self.db.rollback()
        self.assertEqual(self.state()[4],0);self.assertEqual(self.state(p=Q)[4],0)
        self.db.execute('BEGIN IMMEDIATE');self.assertEqual(self.runsql('ServerGap',reason=4).rowcount,3);self.db.commit()
        for p in (P,Q,shared):self.assertEqual(self.state(p=p)[4:6],(1,4))
        self.assertEqual(self.state(s='f'*32),before_other)
        self.assertEqual(self.db.execute('SELECT version FROM united_engine_schema').fetchone()[0],2)
    def test_checkpoint_coverage(self):
        self.prepared();self.commitstate(1,p=Q)
        for domain in range(1,10):
            self.runsql('Checkpoint',domain=domain,seq=0,hash=H)
            self.runsql('Checkpoint',p=Q,domain=domain,seq=0,hash=H)
        self.assertEqual(self.runsql('CheckpointCoverage',cursor=0).fetchone()[0],9)
        self.db.execute('DELETE FROM united_source_checkpoint WHERE server=? AND scope=? AND domain=3',(S,P))
        self.assertEqual(self.runsql('CheckpointCoverage',cursor=0).fetchone()[0],8)
        self.runsql('Checkpoint',domain=3,seq=1,hash=H)
        self.assertEqual(self.runsql('CheckpointCoverage',cursor=0).fetchone()[0],8)
        self.runsql('Checkpoint',domain=3,seq=0,hash='z'*64)
        self.assertEqual(self.runsql('CheckpointCoverage',cursor=0).fetchone()[0],8)
        self.runsql('Checkpoint',domain=3,seq=0,hash=H)
        self.assertEqual(self.runsql('CheckpointCoverage',cursor=0).fetchone()[0],9)
        self.assertEqual(self.runsql('CheckpointCoverage',p=Q,cursor=0).fetchone()[0],9)
    def test_observed_gap_does_not_invalidate_newer_commit(self):
        self.prepared();observed=self.state();self.append(1)
        self.commitstate(2);newer=self.state()
        self.assertEqual(self.runsql('GapIfSerial',reason=4,serial=observed[1]).rowcount,0)
        self.assertEqual(self.state(),newer)
        self.assertEqual(self.runsql('GapIfSerial',reason=4,serial=newer[1]).rowcount,1)
        self.assertEqual(self.state()[4:6],(1,4))
    def test_process_exit_mid_transaction(self):
        self.prepared();self.append(1);before=self.state()
        # Force process exit without closing SQLite or rolling back explicitly.
        child = """import sqlite3, sys, os
p,scope,server,sql,root,h = sys.argv[1:]
db=sqlite3.connect(p,isolation_level=None);db.execute('PRAGMA synchronous=FULL');db.execute('BEGIN IMMEDIATE')
db.execute('INSERT INTO test_projection VALUES(?,?)',(scope,'partial'))
db.execute('INSERT INTO united_source_checkpoint VALUES(?,?,?,?,?)',(server,scope,3,1,h))
db.execute('INSERT INTO united_revision_log VALUES(?,?,?,?,?,?)',(server,scope,2,0,1,root))
db.execute(sql,dict(s=server,p=scope,generation=2,cursor=1,shared=0,serial=2,base=1,head=1))
os._exit(37)
"""
        result=subprocess.run([sys.executable,'-c',child,str(self.path),P,S,SQL['CommitState'],R,H],check=False)
        self.assertEqual(result.returncode,37);self.db.close();self.db=self.open()
        self.assertEqual(self.state(),before)
        self.assertEqual(self.db.execute('SELECT count(*) FROM test_projection').fetchone()[0],0)
        self.assertEqual(self.db.execute('SELECT count(*) FROM united_source_checkpoint').fetchone()[0],0)
        self.assertEqual(self.db.execute('SELECT count(*) FROM united_revision_log').fetchone()[0],0)
    def test_fk_constraints(self):
        with self.assertRaises(sqlite3.IntegrityError):self.runsql('Append',s='0'*32,seq=1,id='1'*32,domain=3,kind=1,root=R,source=R)
        with self.assertRaises(sqlite3.IntegrityError):self.db.execute('UPDATE united_engine_state SET cursor=1 WHERE server=? AND scope=?',(S,P))

if __name__=='__main__':unittest.main(verbosity=2)
