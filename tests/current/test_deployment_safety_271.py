"""Storage-engine and source-contract checks; not a substitute for C# tests."""
import sqlite3
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SERVICES = ROOT / 'src/Jellyfin.Plugin.MisioFlix/Services'
DISK = (SERVICES / 'UnitedCatalogDisk.cs').read_text()
SOURCE = (SERVICES / 'UnitedSourceDatabase.cs').read_text()
DDL = DISK.split('internal const string DatabaseDdl = """', 1)[1].split('""";', 1)[0]
SOURCE_DDL = SOURCE.split('internal const string SourceDdl="""', 1)[1].split('""";', 1)[0]

class DeploymentSafety(unittest.TestCase):
    def test_backup_restore_preserves_authoritative_data(self):
        with tempfile.TemporaryDirectory() as folder:
            live = sqlite3.connect(Path(folder)/'active.db')
            backup = sqlite3.connect(Path(folder)/'backup.db')
            try:
                live.executescript(DDL + SOURCE_DDL)
                live.execute('PRAGMA user_version=1')
                live.execute('INSERT INTO source_migrations VALUES(?)', ('history',))
                live.execute('INSERT INTO source_records VALUES(?,?,?,?)', ('history','user','episode','{"rounds":[1,2]}'))
                live.commit()
                live.backup(backup)
                live.execute('UPDATE source_records SET json=?', ('{"rounds":[1,2,3]}',))
                live.commit()
                backup.backup(live)
                self.assertEqual(live.execute('SELECT json FROM source_records').fetchone()[0], '{"rounds":[1,2]}')
                self.assertEqual(live.execute('PRAGMA quick_check').fetchone()[0], 'ok')
                self.assertEqual(live.execute('PRAGMA foreign_key_check').fetchall(), [])
                self.assertEqual(live.execute('SELECT domain FROM source_migrations').fetchone()[0], 'history')
            finally:
                backup.close()
                live.close()

    def test_migration_marker_matches_all_source_domains(self):
        with sqlite3.connect(':memory:') as db:
            db.executescript(DDL + SOURCE_DDL)
            db.execute('INSERT INTO source_records VALUES(?,?,?,?)', ('history','user','episode','{}'))
            query = 'SELECT 1 FROM source_records r LEFT JOIN source_migrations m ON m.domain=r.domain WHERE m.domain IS NULL LIMIT 1'
            self.assertEqual(db.execute(query).fetchone(), (1,))
            db.execute('INSERT INTO source_migrations VALUES(?)', ('history',))
            self.assertIsNone(db.execute(query).fetchone())
            self.assertIn(query, SOURCE)

    def test_source_data_are_not_subject_to_cache_quota(self):
        self.assertNotRegex(DISK, r'"PRAGMA\s+max_page_count\s*=')
        self.assertIn('DatabaseWarningBytes', DISK)
        self.assertIn('storageWarning=bytes>=DatabaseWarningBytes', DISK)
        self.assertIn('source.BackupDatabase(destination)', SOURCE)
        self.assertIn('ValidateRestoreDatabase(source)', SOURCE)
        self.assertNotIn('File.Move(temp,DatabasePath', SOURCE)

    def test_sqlite_test_runtime_security(self):
        import xml.etree.ElementTree as ET
        fixture = ROOT / 'tests/watch-rounds'
        project = ET.parse(fixture / 'WatchRounds.csproj')
        packages = {p.attrib['Include']: p.attrib['Version'] for p in project.findall('.//PackageReference')}
        self.assertEqual(packages.get('SQLitePCLRaw.bundle_e_sqlite3'), '3.0.5')
        self.assertNotIn('SQLitePCLRaw.lib.e_sqlite3', packages)
        self.assertIn('NU1903', project.findtext('.//WarningsAsErrors'))
        self.assertIn('NU1904', project.findtext('.//WarningsAsErrors'))
        self.assertIn('SELECT sqlite_version()', (fixture / 'Program.cs').read_text())
