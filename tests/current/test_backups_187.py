from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
SERVICE=(ROOT/'Services/MisioFlixBackupService.cs').read_text(encoding='utf8')
CTRL=(ROOT/'Controllers/MisioFlixBackupController.cs').read_text(encoding='utf8')
UI=(ROOT/'Web/configPage.html').read_text(encoding='utf8')
REG=(ROOT/'Services/ScriptInjection.cs').read_text(encoding='utf8')
class Backups187(unittest.TestCase):
    def test_calendar_and_twenty_update_pairs(self):
        for s in ['MonthlyKeep = 6','UpdateKeep = 20','DateTime.DaysInMonth(date.Year, date.Month)','AddDays(1 - DailyKeep(today))','AddMonths(1 - MonthlyKeep)','Skip(UpdateKeep)','"przed-" + CurrentVersion + "-do-" + target']:
            self.assertIn(s,SERVICE)
    def test_verified_before_publish_and_rotation(self):
        self.assertLess(SERVICE.index('Verify(tmp);'),SERVICE.index('File.Move(tmp, path, true)'))
        self.assertIn('SHA256.HashData',SERVICE)
        self.assertIn('manifest.Sha256.TryGetValue',SERVICE)
        self.assertIn('Rotate(today); // never remove old snapshots before a new one has been verified',SERVICE)
    def test_install_waits_for_backup(self):
        install=UI.split('async function install(){',1)[1].split('refs.check.addEventListener',1)[0]
        self.assertLess(install.index("await query('MisioFlix/api/backups/before-update'"),install.index("await query('Packages/Installed/MisioFlix?"))
        self.assertIn('catch(error)',install)
    def test_admin_only_and_version_guard(self):
        self.assertIn('[Authorize(Policy = Policies.RequiresElevation)]',CTRL)
        self.assertIn('payload.Manifest.Version != CurrentVersion',SERVICE)
        self.assertIn('File.Move(tmp,Pending,true)',SERVICE)
        self.assertIn('name != Path.GetFileName(name)',SERVICE)
        self.assertIn('Verify(path); return new FileStream',SERVICE)
    def test_data_and_native_ratings(self):
        for s in ['watch-history.json','hidden-resume.json','removed-resume.json','nfo-collections-state.json','configuration.xml','ratings.json','GetUserDataBatch','new UpdateUserItemDataDto { Rating = score }']:
            self.assertIn(s,SERVICE)
        self.assertIn('File.SetUnixFileMode',SERVICE)
        self.assertIn('Apply(rollback,ReadRatings',SERVICE)
        self.assertLess(REG.index('AddHostedService<MisioFlixBackupService>'),REG.index('AddHostedService<MisioFlixWatchHistoryService>'))
