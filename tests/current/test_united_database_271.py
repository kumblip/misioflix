"""Exercise the actual production SQLite DDL using Python's SQLite engine.
These are storage-level tests, not execution of the C# source adapter."""
import re, sqlite3, tempfile, unittest
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
DISK=(ROOT/'Services/UnitedCatalogDisk.cs').read_text()
DDL=DISK.split('internal const string DatabaseDdl = """',1)[1].split('""";',1)[0]
class UnitedDatabase(unittest.TestCase):
 def setUp(self):
  self.folder=tempfile.TemporaryDirectory();self.path=Path(self.folder.name)/'united.db';self.db=sqlite3.connect(self.path);self.db.execute('PRAGMA foreign_keys=ON');self.db.executescript(DDL)
 def tearDown(self): self.db.close();self.folder.cleanup()
 def profiles(self):
  self.db.executemany('INSERT INTO profiles VALUES(?,?,?,?,?)',[('s','a','r1','{}',1),('s','b','r2','{}',1)])
  self.db.execute('INSERT INTO shared_items VALUES(?,?,?,?)',('s','i','h','{"title":"Test"}'))
  self.db.executemany('INSERT INTO profile_items VALUES(?,?,?,?,?,?)',[('s','a','i','ra','h','{"rating":1}'),('s','b','i','rb','h','{"rating":9}')])
  self.db.execute('INSERT INTO shared_libraries VALUES(?,?,?,?)',('s','l','h','{"name":"Library"}'))
  self.db.executemany('INSERT INTO profile_libraries VALUES(?,?,?,?,?,?)',[('s','a','l',0,'h','{}'),('s','b','l',0,'h','{}')])
  self.db.execute('INSERT INTO shared_relations VALUES(?,?,?,?)',('s','i','library_ids','l'))
  self.db.executemany('INSERT INTO profile_relations VALUES(?,?,?,?,?,?)',[('s','a','i','library_ids',0,'l'),('s','b','i','library_ids',0,'l')]);self.db.commit()
 def count(self,table):return self.db.execute(f'SELECT COUNT(*) FROM {table}').fetchone()[0]
 def test_common_and_private_are_distinct(self):
  self.profiles();self.assertEqual(self.count('shared_items'),1);self.assertEqual(self.count('profile_items'),2);self.assertEqual(self.count('shared_libraries'),1);self.assertEqual(self.count('shared_relations'),1)
  self.db.execute('UPDATE profile_items SET personal_json=? WHERE server=? AND profile=? AND item=?',('{"rating":2}','s','a','i'))
  self.assertEqual(self.db.execute('SELECT personal_json FROM profile_items WHERE profile="b"').fetchone()[0],'{"rating":9}')
 def test_old_metadata_variant_is_retained_until_last_reference(self):
  self.profiles();self.db.execute('INSERT INTO shared_items VALUES(?,?,?,?)',('s','i','h2','{"title":"Renamed"}'))
  self.db.execute('UPDATE profile_items SET shared_hash="h2" WHERE profile="a"');self.assertEqual(self.count('shared_items'),2)
  self.db.execute('UPDATE profile_items SET shared_hash="h2" WHERE profile="b"');self.assertEqual(self.count('shared_items'),1)
 def test_profile_removal_does_not_remove_other_profiles_common_data(self):
  self.profiles();self.db.execute('DELETE FROM profiles WHERE profile="a"');self.assertEqual(self.count('profile_items'),1);self.assertEqual(self.count('shared_items'),1);self.assertEqual(self.count('shared_relations'),1);self.assertEqual(self.count('shared_libraries'),1)
  self.db.execute('DELETE FROM profiles WHERE profile="b"');self.assertEqual(self.count('shared_items'),0);self.assertEqual(self.count('shared_relations'),0);self.assertEqual(self.count('shared_libraries'),0)
 def test_single_mal_entry_and_rollback(self):
  self.profiles();self.db.executemany('INSERT INTO profile_mal_entries VALUES(?,?,?,?,?)',[('s','a','20','7','v1'),('s','a','21','8','v2'),('s','b','20','3','v3')]);self.db.commit()
  self.db.execute('UPDATE profile_mal_entries SET entry_json="9",version_json="v4" WHERE server="s" AND profile="a" AND mal_id="20"');self.db.execute('UPDATE profiles SET revision="next" WHERE profile="a"');self.db.rollback()
  self.assertEqual(self.db.execute('SELECT entry_json FROM profile_mal_entries WHERE profile="a" AND mal_id="20"').fetchone()[0],'7')
  self.db.execute('UPDATE profile_mal_entries SET entry_json="9",version_json="v4" WHERE server="s" AND profile="a" AND mal_id="20"');self.db.commit()
  self.assertEqual(self.db.execute('SELECT profile,mal_id,entry_json FROM profile_mal_entries ORDER BY profile,mal_id').fetchall(),[('a','20','9'),('a','21','8'),('b','20','3')])
 def test_foreign_keys_and_server_partition(self):
  self.profiles()
  with self.assertRaises(sqlite3.IntegrityError):self.db.execute('INSERT INTO profile_items VALUES("other","a","i","r","h","{}")')
  with self.assertRaises(sqlite3.IntegrityError):self.db.execute('INSERT INTO profile_relations VALUES("s","a","i","library_ids",1,"foreign")')
  self.assertEqual(self.db.execute('PRAGMA foreign_key_check').fetchall(),[])
 def test_backup_is_independent_and_integral(self):
  self.profiles();copy=sqlite3.connect(Path(self.folder.name)/'backup.db')
  try:
   self.db.backup(copy);self.db.execute('DELETE FROM profiles WHERE profile="a"');self.db.commit()
   self.assertEqual(copy.execute('SELECT COUNT(*) FROM profiles').fetchone()[0],2);self.assertEqual(copy.execute('PRAGMA integrity_check').fetchone()[0],'ok')
  finally:copy.close()
 def test_carousel_due_query_uses_profile_deadline_index(self):
  self.profiles()
  self.db.execute('UPDATE profiles SET header_json=? WHERE profile=?',('{"carouselNextCheck":1000}', 'a'))
  self.db.execute('UPDATE profiles SET header_json=? WHERE profile=?',('{"carouselNextCheck":2000}', 'b'))
  self.db.execute('INSERT INTO profiles VALUES(?,?,?,?,?)',('s','c','r3','{}',0))
  query="SELECT server,profile FROM profiles WHERE json_extract(header_json,'$.carouselNextCheck') <= ? ORDER BY json_extract(header_json,'$.carouselNextCheck') LIMIT 8"
  self.assertEqual(self.db.execute(query,(1500,)).fetchall(),[('s','a')])
  self.assertIn('carousel_due',str(self.db.execute('EXPLAIN QUERY PLAN '+query,(1500,)).fetchall()))
  self.assertEqual(self.count('profile_items'),2)
 def test_carousel_view_partitions_and_atomic_updates(self):
  self.profiles();self.db.executemany('INSERT INTO profile_carousel_views VALUES(?,?,?,?)',[('s','a','custom:x','["i"]'),('s','b','custom:x','[]'),('s','a','custom:y','[]')]);self.db.commit()
  self.db.execute('UPDATE profile_carousel_views SET members_json=? WHERE server=? AND profile=? AND view_key=?',('[]','s','a','custom:x'))
  self.db.execute('UPDATE profiles SET revision="new" WHERE profile="a"');self.db.rollback()
  self.assertEqual(self.db.execute('SELECT members_json FROM profile_carousel_views WHERE profile="a" AND view_key="custom:x"').fetchone()[0],'["i"]')
  self.db.execute('DELETE FROM profiles WHERE profile="a"');self.assertEqual(self.db.execute('SELECT profile,view_key FROM profile_carousel_views').fetchall(),[('b','custom:x')]);self.assertEqual(self.count('shared_items'),1)
  with self.assertRaises(sqlite3.IntegrityError):self.db.execute('INSERT INTO profile_carousel_views VALUES(?,?,?,?)',('s','missing','custom:x','[]'))
  with self.assertRaises(sqlite3.IntegrityError):self.db.execute('INSERT INTO profile_carousel_views VALUES(?,?,?,?)',('s','b','custom:invalid','not json'))
 def test_new_storage_names_and_no_active_old_disk_code(self):
  project=(ROOT/'Services/MisioFlixUnitedCatalog.cs').read_text();browser=(ROOT/'Web/united-catalog.js').read_text()
  self.assertIn('"united-database-v1"',project);self.assertIn("'mf-united-database-v1'",browser)
  for name in ('ReadSplitAsync','PrepareSplitAsync','TryAppendDiskDeltaAsync','technical-v2.json'):
   self.assertNotIn(name,DISK+(ROOT/'Services/UnitedCatalogStore.cs').read_text()+(ROOT/'Services/UnitedCatalogDiskDelta.cs').read_text())
if __name__=='__main__':unittest.main()

class UnitedSourceRecords(unittest.TestCase):
 def setUp(self):
  self.db=sqlite3.connect(':memory:');self.db.executescript(DDL);source=(ROOT/'Services/UnitedSourceDatabase.cs').read_text();self.db.executescript(source.split('internal const string SourceDdl="""',1)[1].split('""";',1)[0])
 def tearDown(self): self.db.close()
 def test_migration_marker_and_source_data_rollback_together(self):
  self.db.execute('INSERT INTO source_records VALUES(?,?,?,?)',('watch-history','a','title','{"rounds":[1,2]}'));self.db.execute('INSERT INTO source_migrations VALUES(?)',('watch-history',));self.db.rollback();self.assertEqual(self.db.execute('SELECT count(*) FROM source_records').fetchone()[0],0);self.assertEqual(self.db.execute('SELECT count(*) FROM source_migrations').fetchone()[0],0)
 def test_source_data_survive_catalog_removal_and_profiles_stay_separate(self):
  self.db.executemany('INSERT INTO source_records VALUES(?,?,?,?)',[('watch-history','a','title','{"rounds":[1,2]}'),('watch-history','b','title','{"rounds":[1]}')]);self.db.execute('INSERT INTO profiles VALUES(?,?,?,?,?)',('s','a','r','{}',1));self.db.execute('DELETE FROM profiles');self.assertEqual(self.db.execute('SELECT count(*) FROM source_records').fetchone()[0],2);self.db.execute('UPDATE source_records SET json=? WHERE domain=? AND owner=? AND record_key=?',('{"rounds":[1,2,3]}','watch-history','a','title'));self.assertEqual(self.db.execute('SELECT json FROM source_records WHERE owner="b"').fetchone()[0],'{"rounds":[1]}')
