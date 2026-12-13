namespace MisioFlix.United.Development;

// Additive, experimental schema. Never invoked by the 279 plugin.
internal static class EngineSql
{
    internal const string Schema = """
CREATE TABLE IF NOT EXISTS united_engine_schema (
 id INTEGER PRIMARY KEY CHECK(id=1), version INTEGER NOT NULL CHECK(version=4));
INSERT INTO united_engine_schema(id,version) VALUES(1,4) ON CONFLICT(id) DO NOTHING;
CREATE TABLE IF NOT EXISTS united_engine_state (
 server TEXT NOT NULL, scope TEXT NOT NULL,
 generation INTEGER NOT NULL DEFAULT 0 CHECK(generation>=0),
 serial INTEGER NOT NULL DEFAULT 0 CHECK(serial>=0),
 head INTEGER NOT NULL DEFAULT 0 CHECK(head>=0),
 cursor INTEGER NOT NULL DEFAULT 0 CHECK(cursor>=0 AND cursor<=head),
 gap INTEGER NOT NULL DEFAULT 1 CHECK(gap IN (0,1)),
 gap_reason INTEGER NOT NULL DEFAULT 1 CHECK(gap_reason BETWEEN 0 AND 6),
 prepared INTEGER NOT NULL DEFAULT 0 CHECK(prepared IN (0,1)),
 shared_generation INTEGER NOT NULL DEFAULT 0 CHECK(shared_generation>=0),
 CHECK((gap=0 AND gap_reason=0) OR (gap=1 AND gap_reason<>0)),
 CHECK(prepared=1 OR gap=1),
 PRIMARY KEY(server,scope)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_retired_scope (
 server TEXT NOT NULL, scope TEXT NOT NULL CHECK(scope<>'00000000000000000000000000000000'),
 PRIMARY KEY(server,scope),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_change_log (
 server TEXT NOT NULL, scope TEXT NOT NULL, sequence INTEGER NOT NULL CHECK(sequence>0),
 event_id TEXT NOT NULL, domain INTEGER NOT NULL CHECK(domain BETWEEN 1 AND 9),
 kind INTEGER NOT NULL CHECK(kind BETWEEN 1 AND 3), root TEXT NOT NULL, source_id TEXT NOT NULL,
 PRIMARY KEY(server,scope,sequence), UNIQUE(server,scope,event_id),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS united_changes_root ON united_change_log(server,scope,domain,root,sequence);
CREATE TABLE IF NOT EXISTS united_source_checkpoint (
 server TEXT NOT NULL, scope TEXT NOT NULL, domain INTEGER NOT NULL CHECK(domain BETWEEN 1 AND 9),
 sequence INTEGER NOT NULL CHECK(sequence>=0), fingerprint TEXT NOT NULL,
 PRIMARY KEY(server,scope,domain),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_source_fingerprint (
 server TEXT NOT NULL, scope TEXT NOT NULL, domain INTEGER NOT NULL CHECK(domain BETWEEN 1 AND 9),
 source_id TEXT NOT NULL, root TEXT NOT NULL, fingerprint TEXT NOT NULL,
 PRIMARY KEY(server,scope,domain,source_id),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS united_fingerprint_root ON united_source_fingerprint(server,scope,domain,root,source_id);
CREATE TABLE IF NOT EXISTS united_dependency (
 server TEXT NOT NULL, scope TEXT NOT NULL, kind INTEGER NOT NULL CHECK(kind BETWEEN 1 AND 4),
 source_id TEXT NOT NULL, dependent_id TEXT NOT NULL,
 PRIMARY KEY(server,scope,kind,source_id,dependent_id),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS united_dependency_reverse ON united_dependency(server,scope,dependent_id,kind,source_id);
CREATE TABLE IF NOT EXISTS united_revision_log (
 server TEXT NOT NULL, scope TEXT NOT NULL, generation INTEGER NOT NULL CHECK(generation>0),
 ordinal INTEGER NOT NULL CHECK(ordinal>=0), kind INTEGER NOT NULL CHECK(kind BETWEEN 1 AND 4),
 item_id TEXT NOT NULL,
 PRIMARY KEY(server,scope,generation,ordinal),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;

CREATE TABLE IF NOT EXISTS united_temporal_coverage (
 server TEXT NOT NULL, scope TEXT NOT NULL, generation INTEGER NOT NULL, cursor INTEGER NOT NULL,
 PRIMARY KEY(server,scope),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_temporal_due (
 server TEXT NOT NULL, scope TEXT NOT NULL, root TEXT NOT NULL, due_ms INTEGER NOT NULL,
 PRIMARY KEY(server,scope,root),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS united_temporal_order ON united_temporal_due(server,scope,due_ms,root);
CREATE TABLE IF NOT EXISTS united_shared_receipt (
 server TEXT NOT NULL, scope TEXT NOT NULL CHECK(scope='00000000000000000000000000000000'),
 generation INTEGER NOT NULL CHECK(generation>0), root_count INTEGER NOT NULL CHECK(root_count BETWEEN 1 AND 256),
 root_hash TEXT NOT NULL, PRIMARY KEY(server,scope,generation),
 FOREIGN KEY(server,scope) REFERENCES united_engine_state(server,scope)) WITHOUT ROWID;
""";
    internal const string Ensure = "INSERT INTO united_engine_state(server,scope) VALUES($s,$p) ON CONFLICT(server,scope) DO NOTHING";
    internal const string State = "SELECT generation,serial,head,cursor,gap,gap_reason,prepared,shared_generation FROM united_engine_state WHERE server=$s AND scope=$p";
    internal const string Existing = "SELECT domain,kind,root,source_id FROM united_change_log WHERE server=$s AND scope=$p AND event_id=$id";
    internal const string Append = "INSERT INTO united_change_log(server,scope,sequence,event_id,domain,kind,root,source_id) VALUES($s,$p,$seq,$id,$domain,$kind,$root,$source)";
    internal const string AdvanceHead = "UPDATE united_engine_state SET head=head+1,serial=serial+1 WHERE server=$s AND scope=$p";
    internal const string Gap = "UPDATE united_engine_state SET gap=1,gap_reason=$reason,serial=serial+1 WHERE server=$s AND scope=$p";
    // A restart is a server-wide continuity barrier, including the shared scope.
    internal const string RestartServer = "UPDATE united_engine_state SET gap=1,gap_reason=2,serial=serial+1 WHERE server=$s";
    internal const string ServerGap = "UPDATE united_engine_state SET gap=1,gap_reason=$reason,serial=serial+1 WHERE server=$s";
    // Check exactly the nine bounded domain checkpoints, never the source rows.
    internal const string CheckpointCoverage = "SELECT count(*) FROM united_source_checkpoint WHERE server=$s AND scope=$p AND sequence BETWEEN 0 AND $cursor AND length(fingerprint)=64 AND fingerprint NOT GLOB '*[^0-9a-f]*'";
    internal const string GapIfSerial = "UPDATE united_engine_state SET gap=1,gap_reason=$reason,serial=serial+1 WHERE server=$s AND scope=$p AND serial=$serial AND gap=0";
    internal const string Pending = "SELECT sequence,event_id,domain,kind,root,source_id FROM united_change_log WHERE server=$s AND scope=$p AND sequence>$cursor ORDER BY sequence LIMIT $limit";
    internal const string CommitState = """
UPDATE united_engine_state SET generation=$generation,cursor=$cursor,serial=serial+1,
 gap=0,gap_reason=0,prepared=1,shared_generation=$shared
 WHERE server=$s AND scope=$p AND serial=$serial AND generation=$base AND head=$head
""";
    internal const string Checkpoint = """
INSERT INTO united_source_checkpoint(server,scope,domain,sequence,fingerprint) VALUES($s,$p,$domain,$seq,$hash)
 ON CONFLICT(server,scope,domain) DO UPDATE SET sequence=excluded.sequence,fingerprint=excluded.fingerprint
""";
    internal const string Invalidate = "UPDATE united_engine_state SET prepared=0,gap=1,gap_reason=6,serial=serial+1 WHERE server=$s AND scope=$p";
    internal const string ClearCheckpoints = "DELETE FROM united_source_checkpoint WHERE server=$s AND scope=$p";
    internal const string ClearFingerprints = "DELETE FROM united_source_fingerprint WHERE server=$s AND scope=$p";
    internal const string ClearDependencies = "DELETE FROM united_dependency WHERE server=$s AND scope=$p";
    internal const string PutFingerprint = "INSERT INTO united_source_fingerprint(server,scope,domain,source_id,root,fingerprint) VALUES($s,$p,$domain,$id,$root,$hash) ON CONFLICT(server,scope,domain,source_id) DO UPDATE SET root=excluded.root,fingerprint=excluded.fingerprint";
    internal const string DeleteFingerprint = "DELETE FROM united_source_fingerprint WHERE server=$s AND scope=$p AND domain=$domain AND source_id=$id";
    internal const string PutDependency = "INSERT INTO united_dependency(server,scope,kind,source_id,dependent_id) VALUES($s,$p,$kind,$id,$target) ON CONFLICT DO NOTHING";
    internal const string DeleteDependency = "DELETE FROM united_dependency WHERE server=$s AND scope=$p AND kind=$kind AND source_id=$id AND dependent_id=$target";
    internal const string Revision = "INSERT INTO united_revision_log(server,scope,generation,ordinal,kind,item_id) VALUES($s,$p,$generation,$ordinal,$kind,$id)";
    internal const string PruneEvents = "DELETE FROM united_change_log WHERE server=$s AND scope=$p AND sequence<=$cut";
    internal const string PruneRevisions = "DELETE FROM united_revision_log WHERE server=$s AND scope=$p AND generation<=$cut";
}
