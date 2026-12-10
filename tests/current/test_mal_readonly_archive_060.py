"""Guardrails for the deliberately read-only MAL archive (independent of Simkl)."""
from version_contract import CURRENT_RELEASE
import json
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
SRC = ROOT / 'src' / 'Jellyfin.Plugin.MisioFlix'
ARCHIVE = (SRC / 'Services' / 'MisioFlixMalArchiveService.cs').read_text('utf-8')
MAL = (SRC / 'Services' / 'MisioFlixMalService.cs').read_text('utf-8')
CONTROLLER = (SRC / 'Controllers' / 'MisioFlixController.cs').read_text('utf-8')
CLIENT = (SRC / 'Web' / 'mal.js').read_text('utf-8')
REGISTRATOR = (SRC / 'Services' / 'ScriptInjection.cs').read_text('utf-8')

class ReadOnlyArchive060(unittest.TestCase):
    def test_version(self):
        self.assertEqual(json.loads((ROOT/'meta.json').read_text())['version'], CURRENT_RELEASE)
    def test_complete_unfiltered_paginated_list(self):
        self.assertIn('FetchFullArchiveAsync', MAL)
        self.assertIn('users/@me/animelist?fields={fields}', MAL)
        self.assertIn('num_times_rewatched,is_rewatching', MAL)
        self.assertIn('nsfw=true', MAL)
        self.assertIn('paging', MAL)
        self.assertIn('entries.TryAdd(id, item.Clone())', MAL)
        self.assertIn('throw new JsonException', MAL)
        self.assertNotIn('status=completed', MAL)
    def test_archive_cannot_write_to_mal(self):
        self.assertNotIn('HttpMethod.Patch', ARCHIVE)
        self.assertNotIn('HttpMethod.Post', ARCHIVE)
        self.assertNotIn('HttpMethod.Delete', ARCHIVE)
        self.assertNotIn('HttpMethod.Put', ARCHIVE)
        self.assertNotRegex(CONTROLLER, r'api/mal/archive/(?:import|restore|update|patch)')
        self.assertIn('"api/mal/update"', CONTROLLER)
        self.assertIn('new MalUpdate(input.Status', CONTROLLER)
        self.assertIn('_malArchive.UpdateItemAsync(user,malId', CONTROLLER)
        self.assertEqual(MAL.count('SendJsonAsync(HttpMethod.Patch'),1)
    def test_per_user_per_account_files_and_atomic_write(self):
        self.assertIn('Normalize(user)', ARCHIVE)
        self.assertIn('_mal.LinkedMalAccountId(user)', ARCHIVE)
        self.assertIn('File.Move(tmp, path, true)', ARCHIVE)
        self.assertIn('FileGate(user)', ARCHIVE)
        self.assertIn('downloaded.MalUserId != connection.MalUserId', ARCHIVE)
    def test_periodic_backups_and_failure_retention(self):
        for literal in ['TimeSpan.FromDays(7)', 'TimeSpan.FromHours(24)', '"daily"', '"monthly"', 'Prune(Path.Combine(dir, "daily"), DateTime.DaysInMonth(now.Year, now.Month))', 'Prune(Path.Combine(dir, "monthly"), MisioFlixBackupService.MonthlyKeep)']:
            self.assertIn(literal, ARCHIVE)
        self.assertLess(ARCHIVE.index('FetchFullArchiveAsync'), ARCHIVE.index('_mal.WriteLocalArchive(user,new MisioFlixMalService.LocalArchive'))
        self.assertIn('_running.TryRemove', ARCHIVE)
        self.assertIn('if(changed)', ARCHIVE)
    def test_auth_only_backup_download(self):
        self.assertRegex(CONTROLLER, r'\[HttpGet\("api/mal/archive/download"\)\]\s*\[Authorize\]')
        self.assertRegex(CONTROLLER, r'\[HttpGet\("api/mal/archive/status"\)\]\s*\[Authorize\]')
        self.assertIn('GetAuthenticatedUserIdAsync(Request', CONTROLLER)
        self.assertIn('ValidKey(kind, key)', ARCHIVE)
    def test_download_not_import(self):
        self.assertIn("Pobierz wybraną kopię", CLIENT)
        self.assertIn("/archive/download?kind=", CLIENT)
        self.assertNotIn('Importuj', CLIENT)
        self.assertNotIn('Przywróć z kopii', CLIENT)
        self.assertIn('mal-archive.css', REGISTRATOR)
        self.assertIn('mf-mal-archive', (SRC/'Web'/'mal-archive.css').read_text('utf8'))
    def test_removed_integration_does_not_change_archive(self):
        self.assertFalse((SRC/'Web'/'simkl.js').exists())
        self.assertNotIn('MisioFlixSimkl',REGISTRATOR)
        self.assertIn('MisioFlixMalArchiveHostedService',REGISTRATOR)
        self.assertIn('MisioFlixMalArchiveService',REGISTRATOR)

if __name__ == '__main__':
    unittest.main()
