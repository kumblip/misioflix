namespace MisioFlix.United.Development;
internal static class ProductionRowFixture
{
    internal const string DatabaseDdl = """
CREATE TABLE IF NOT EXISTS profiles (
 server TEXT NOT NULL, profile TEXT NOT NULL, revision TEXT NOT NULL,
 header_json TEXT NOT NULL, row_count INTEGER NOT NULL CHECK(row_count>=0),
 PRIMARY KEY(server,profile)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS carousel_due ON profiles(json_extract(header_json,'$.carouselNextCheck')) WHERE json_extract(header_json,'$.carouselNextCheck') IS NOT NULL;
CREATE TABLE IF NOT EXISTS profile_carousel_views (
 server TEXT NOT NULL, profile TEXT NOT NULL, view_key TEXT NOT NULL,
 members_json TEXT NOT NULL CHECK(json_valid(members_json)),
 PRIMARY KEY(server,profile,view_key),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS shared_items (
 server TEXT NOT NULL, item TEXT NOT NULL, content_hash TEXT NOT NULL, json TEXT NOT NULL,
 PRIMARY KEY(server,item,content_hash)
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS profile_items (
 server TEXT NOT NULL, profile TEXT NOT NULL, item TEXT NOT NULL,
 row_hash TEXT NOT NULL, shared_hash TEXT NOT NULL, personal_json TEXT NOT NULL,
 PRIMARY KEY(server,profile,item),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE,
 FOREIGN KEY(server,item,shared_hash) REFERENCES shared_items(server,item,content_hash)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS item_refs ON profile_items(server,item,shared_hash);
CREATE TABLE IF NOT EXISTS shared_relations (
 server TEXT NOT NULL, item TEXT NOT NULL, kind TEXT NOT NULL, target TEXT NOT NULL,
 PRIMARY KEY(server,item,kind,target)
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS profile_relations (
 server TEXT NOT NULL, profile TEXT NOT NULL, item TEXT NOT NULL, kind TEXT NOT NULL,
 ordinal INTEGER NOT NULL, target TEXT NOT NULL,
 PRIMARY KEY(server,profile,item,kind,ordinal),
 FOREIGN KEY(server,profile,item) REFERENCES profile_items(server,profile,item) ON DELETE CASCADE,
 FOREIGN KEY(server,item,kind,target) REFERENCES shared_relations(server,item,kind,target)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS relation_refs ON profile_relations(server,item,kind,target);
CREATE INDEX IF NOT EXISTS carousel_members ON profile_relations(server,profile,kind,target,item);
CREATE TRIGGER IF NOT EXISTS relation_unref_delete AFTER DELETE ON profile_relations BEGIN
 DELETE FROM shared_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target
 AND NOT EXISTS(SELECT 1 FROM profile_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target);
END;
CREATE TRIGGER IF NOT EXISTS relation_unref_update AFTER UPDATE OF target ON profile_relations
 WHEN OLD.target<>NEW.target BEGIN
 DELETE FROM shared_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target
 AND NOT EXISTS(SELECT 1 FROM profile_relations WHERE server=OLD.server AND item=OLD.item AND kind=OLD.kind AND target=OLD.target);
END;
CREATE TABLE IF NOT EXISTS shared_libraries (
 server TEXT NOT NULL, library TEXT NOT NULL, content_hash TEXT NOT NULL, json TEXT NOT NULL,
 PRIMARY KEY(server,library,content_hash)
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS profile_libraries (
 server TEXT NOT NULL, profile TEXT NOT NULL, library TEXT NOT NULL, ordinal INTEGER NOT NULL,
 shared_hash TEXT NOT NULL, personal_json TEXT NOT NULL,
 PRIMARY KEY(server,profile,library),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE,
 FOREIGN KEY(server,library,shared_hash) REFERENCES shared_libraries(server,library,content_hash)
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS library_refs ON profile_libraries(server,library,shared_hash);
CREATE TABLE IF NOT EXISTS profile_mal_entries (
 server TEXT NOT NULL, profile TEXT NOT NULL, mal_id TEXT NOT NULL,
 entry_json TEXT, version_json TEXT,
 CHECK(entry_json IS NOT NULL OR version_json IS NOT NULL),
 PRIMARY KEY(server,profile,mal_id),
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TRIGGER IF NOT EXISTS item_unref_delete AFTER DELETE ON profile_items BEGIN
 DELETE FROM shared_items WHERE server=OLD.server AND item=OLD.item AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_items WHERE server=OLD.server AND item=OLD.item AND shared_hash=OLD.shared_hash);
END;
CREATE TRIGGER IF NOT EXISTS item_unref_update AFTER UPDATE OF shared_hash ON profile_items
 WHEN OLD.shared_hash<>NEW.shared_hash BEGIN
 DELETE FROM shared_items WHERE server=OLD.server AND item=OLD.item AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_items WHERE server=OLD.server AND item=OLD.item AND shared_hash=OLD.shared_hash);
END;
CREATE TRIGGER IF NOT EXISTS library_unref_delete AFTER DELETE ON profile_libraries BEGIN
 DELETE FROM shared_libraries WHERE server=OLD.server AND library=OLD.library AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_libraries WHERE server=OLD.server AND library=OLD.library AND shared_hash=OLD.shared_hash);
END;
CREATE TRIGGER IF NOT EXISTS library_unref_update AFTER UPDATE OF shared_hash ON profile_libraries
 WHEN OLD.shared_hash<>NEW.shared_hash BEGIN
 DELETE FROM shared_libraries WHERE server=OLD.server AND library=OLD.library AND content_hash=OLD.shared_hash
 AND NOT EXISTS(SELECT 1 FROM profile_libraries WHERE server=OLD.server AND library=OLD.library AND shared_hash=OLD.shared_hash);
END;
""";

}
