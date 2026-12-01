from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
JOURNAL=(ROOT/'Services/MisioFlixMalLocalWatchService.cs').read_text()
MAL=(ROOT/'Services/MisioFlixMalService.cs').read_text()
CONTROLLER=(ROOT/'Controllers/MisioFlixController.cs').read_text()
WEB=(ROOT/'Web/mal.js').read_text()
class LocalWatch167(unittest.TestCase):
    def test_journal_is_local_exact_and_durable(self):
        for required in ['UserDataSaved += Saved','UserDataSaveReason.PlaybackProgress','UserDataSaveReason.PlaybackFinished','UserDataSaveReason.TogglePlayed','ep.SeasonId','LocalMalWatchId','MisioFlixMalJournalFiles.Write(file,change)','BaselineEpisodes','BaselineTotal','LinkedMalAccountId(user)!=account']:
            self.assertIn(required,JOURNAL)
        for forbidden in ['HttpMethod.Patch','UpdateAsync(','SaveUserData(','SendJsonAsync(','FirstSeasonMalId(']:
            self.assertNotIn(forbidden,JOURNAL)
    def test_success_only_snapshots_and_backoff(self):
        self.assertIn('if(!complete||!validRows)throw new HttpRequestException',MAL)
        self.assertIn('SaveConfirmed(Path.Combine(ConfirmedFolder(user,account)',MAL)
        self.assertIn('RememberConfirmedItem(user,malId,result,total)',MAL)
        self.assertIn('DateTime.UtcNow.AddMinutes(2)',MAL)
        self.assertIn('when(!cancel.IsCancellationRequested)',MAL)
    def test_endpoint_is_authenticated_local_only(self):
        endpoint=CONTROLLER.split('[HttpGet("api/mal/local-watch")]',1)[1].split('[HttpGet(',1)[0]
        for required in ['[Authorize]','GetAuthenticatedUserIdAsync(Request,cancel)','LinkedMalAccountId(user)','ReadCombinedFrameEntries(user,account)','private, no-store']:
            self.assertIn(required,endpoint)
        for forbidden in ['ReadAllAsync','ReadItemAsync','UpdateAsync','FetchFullArchiveAsync']:
            self.assertNotIn(forbidden,endpoint)
    def test_failure_retains_local_data_and_user_switch_resets(self):
        self.assertIn('localWatchUser===uid&&localWatchAccount===account?{...localWatchEntries}:{}',WEB)
        self.assertIn('if(account>0&&!Array.isArray(data.changes))return',WEB)
        self.assertIn('if(uid!==currentUser||localWatchPromise!==work)return',WEB)
        self.assertIn("localWatchUser='';localWatchAccount=0;localWatchEntries={};localWatchGroups=new Map();",WEB)
