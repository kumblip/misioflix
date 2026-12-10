from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=(ROOT/'Services/MisioFlixMalService.cs').read_text()
A=(ROOT/'Services/MisioFlixMalArchiveService.cs').read_text()
U=(ROOT/'Services/MisioFlixUnitedCatalog.cs').read_text()
C=(ROOT/'Controllers/MisioFlixController.cs').read_text()
J=(ROOT/'Web/mal.js').read_text()
H=(ROOT/'Services/MisioFlixMalArchiveHostedService.cs').read_text()
class MalPolicy269(unittest.TestCase):
 def test_no_remote_data_reads_on_navigation(self):
  self.assertNotIn('CheckDue(',U)
  self.assertIn('TimeSpan.FromDays(7)',A)
  self.assertIn('now-old.LastSuccessUtc<DueInterval',A)
  self.assertIn('_archive.CheckDue(user)',H)
  self.assertEqual(A.count('FetchFullArchiveAsync('),1)
  for start,end in [('public Task<Dictionary<int, MalEntry>> ReadAllAsync','public bool LocalArchiveComplete'),('public Task<MalEntry?> ReadItemAsync','public int? CachedTotalEpisodes'),('public Task<object> DiagnoseItemAsync','internal async Task<MalEntry> UpdateAsync')]:
   body=S.split(start,1)[1].split(end,1)[0]
   self.assertNotIn('SendJsonAsync',body);self.assertNotIn('AccessAsync',body);self.assertIn('ReadLinkedArchive',body)
 def test_explicit_write_only_and_account_bound(self):
  self.assertEqual(S.count('SendJsonAsync(HttpMethod.Patch'),1)
  self.assertEqual(J.count("request('/update','POST'"),1)
  self.assertIn('if(account<=0||account!=input.MalAccount)return Forbid()',C)
  self.assertIn('LinkedMalAccountId(user)!=expectedAccount',S)
  body=A.split('public async Task<(MalEntry Entry,bool LocalSaved,bool NeedsPlanObservation)> UpdateItemAsync',1)[1].split('public ArchiveInfo GetInfo',1)[0]
  self.assertIn('rows[malId]=updated',body);self.assertIn('state with{Count=rows.Count}',body)
  self.assertNotIn('RefreshNowAsync',body);self.assertNotIn('FetchFullArchiveAsync',body);self.assertNotIn('LastSuccessUtc=',body)
 def test_local_archive_and_schedule_partition(self):
  self.assertIn('AccountKey(user,account)',A);self.assertIn('FolderForAccount(user,account)',A);self.assertIn('FileGate(user)',A)
  self.assertIn('actual!=account',S);self.assertIn('parsedId!=id',S)
  self.assertIn('`${compact(server)}:${compact(uid)}:${account}`',J)
  self.assertIn('malAccount:ctx.malAccount',J)
 def test_identical_refresh_does_not_invalidate_catalog(self):
  body=A.split('private async Task<bool> RefreshAsync',1)[1].split('private static byte[] SnapshotBytes',1)[0]
  self.assertIn('JsonElement.DeepEquals',body);self.assertIn('if(changed)',body)
  self.assertIn('return changed',body)
  stamp=A.split('internal string? UnitedArchiveStamp',1)[1].split('public ArchivedWatchStatuses?',1)[0]
  self.assertNotIn('state.json',stamp)
  self.assertIn('if(data.changed===true)',J)
 def test_partial_archive_is_not_authoritative_absence(self):
  self.assertIn('archive?.Complete!=true',S)
  cat=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
  self.assertIn('if(archive?.Complete==true||ids.All(statuses.ContainsKey))',cat)
