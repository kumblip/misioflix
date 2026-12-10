"""SQLite source isolation and static server integration; not a C# execution test."""
from pathlib import Path
import hashlib, json, sqlite3, unittest
R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class DeviceShared271(unittest.TestCase):
 def test_device_records_and_profile_templates_are_separate(self):
  source=(R/'Services/UnitedSourceDatabase.cs').read_text();ddl=source.split('internal const string SourceDdl="""',1)[1].split('""";',1)[0]
  db=sqlite3.connect(':memory:');db.executescript(ddl)
  dev_a=hashlib.sha256(b'a'*64).hexdigest();dev_b=hashlib.sha256(b'b'*64).hexdigest();a='1'*32;b='2'*32
  for domain,owner,key,value in [('device-appearance',dev_a,'state',{'tile':120}),('device-appearance',dev_b,'state',{'tile':80}),('portable-appearance',a,'templates',{'phone':120}),('portable-appearance',b,'templates',{'phone':90})]:
   db.execute('INSERT INTO source_records VALUES (?,?,?,?)',(domain,owner,key,json.dumps(value)))
  db.execute('UPDATE source_records SET json=? WHERE domain=? AND owner=? AND record_key=?',(json.dumps({'tile':140}),'device-appearance',dev_a,'state'))
  self.assertEqual(json.loads(db.execute('SELECT json FROM source_records WHERE domain=? AND owner=?',('device-appearance',dev_b)).fetchone()[0]),{'tile':80})
  self.assertEqual(db.execute('SELECT count(*) FROM source_records WHERE domain=?',('portable-appearance',)).fetchone()[0],2)
  self.assertEqual(json.loads(db.execute('SELECT json FROM source_records WHERE domain=? AND owner=?',('portable-appearance',a)).fetchone()[0]),{'phone':120})
 def test_device_route_authenticated_and_old_catalogue_excluded(self):
  api=(R/'Controllers/MisioFlixController.cs').read_text();device=(R/'Services/MisioFlixAppearance.cs').read_text();project=(R/'Jellyfin.Plugin.MisioFlix.csproj').read_text()
  for method in ('HttpGet','HttpPost'):self.assertIn(f'[{method}("api/device/appearance")]\n    [Authorize]',api)
  self.assertIn('SHA256.HashData',device);self.assertIn('GetAuthenticatedUserIdAsync',device);self.assertIn('"portable-appearance",user.ToString("N")',device)
  for retired in ('OwnCatalogFingerprintCache.cs','StartupCatalogStore.cs'):
   self.assertFalse((R/'Services'/retired).exists());self.assertNotIn(retired,project)
  for route in ['api/catalog','api/catalog/sync','api/catalog/startup','api/catalog/startup/validate','api/catalog/startup/refresh','api/home/startup-mal/refresh']:
   part=api.split('("'+route+'")]',1)[1].split('\n    }',1)[0];self.assertIn('StatusCode(410',part);self.assertNotIn('ReadForAuthenticatedUserAsync',part)
 def test_shared_fields_whitelisted_and_scope_rechecked(self):
  pool=(R/'Services/MisioFlixUnitedSharedInput.cs').read_text();prep=(R/'Services/MisioFlixUnitedPreparation.cs').read_text()
  self.assertIn('SharedFields=["Genres","Overview","DateCreated"]',pool)
  self.assertIn('initial.Shared==now.Shared',pool);self.assertIn('missing.Contains(id)',pool);self.assertIn('found.GetArrayLength()==missing.Length',pool)
  self.assertIn('metadata.ContainsKey(Guid.Parse',pool);self.assertIn('32L*1024*1024',pool)
  self.assertIn('Shared=sharedInput',prep);self.assertIn('VerifyUnitedAdministratorAsync',prep)
if __name__=='__main__':unittest.main()
