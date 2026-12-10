from pathlib import Path
import unittest
S=Path(__file__).resolve().parents[2]/"src/Jellyfin.Plugin.MisioFlix/Services"
P=(S/"MisioFlixUnitedProof.cs").read_text()
M=(S/"MisioFlixUnitedMetadata.cs").read_text()
F=(S/"MisioFlixUnitedFamily.cs").read_text()
C=(S/"MisioFlixUnitedCatalog.cs").read_text()
T=(S/"UnitedCatalogStore.cs").read_text()
H=(S/"MisioFlixWatchHistoryService.cs").read_text()
class UnitedMetadata269(unittest.TestCase):
 def test_mal_account_and_changed_ids(self):
  for term in ('archive=exceptMal?"":Archive','mal=Mal','language=exceptLanguage?"":Language','config=Config'):
   self.assertIn(term,P)
  for term in ('before.Stamp(exceptMal:true)!=previous.MalIndependent','current.Account!=malProof.Account','UnitedMalDependencies.Changed(malProof.Rows,current.Rows)','UnitedMalDependencies.Changed(malProof.PlanRows,current.PlanRows)','previous.MalIds','!changed.Contains(mid)','roots.Add(native.Root)','capture.UseArchive(archive)'):
   self.assertIn(term,M)
  self.assertIn('header["malAccount"]?.GetValue<int>()!=accountId',T)
  self.assertIn('MalIds=malIds',C);self.assertIn('malIds.Remove(id)',F)
  self.assertNotIn('FetchFullArchiveAsync',M+F)
 def test_nfo_changed_sources_and_unchanged_permissions(self):
  for term in ('previous.Files[x.Key]!=x.Value','NfoCandidates(item.Path,native.Type).Where(nfos.Contains)','changed.SetEquals(covered)','roots.Count is >0 and <=UnitedSourceClock.MaxPatchRoots','Files=observed','VerifyUnitedSourcesAsync'):
   self.assertIn(term,M)
  self.assertIn('if(refreshMetadata)',F);self.assertIn('RefreshUnitedNfoFields(pair.Row,pair.Node,nfo,archive)',F)
  self.assertIn('SameUnitedStructure(before,after,patch.RefreshMetadata)',T)
  self.assertIn('trace.SourcesMatch(previous)',F)
 def test_scoped_plan_import_protects_other_roots(self):
  self.assertIn('TryImportUnitedWatchlist',F)
  self.assertIn('afterImport.Stamp(exceptImportedPlans:true)!=guard',F)
  self.assertIn('candidates.Keys.Any(id=>!roots.Contains(id))',H)
  self.assertIn('reconciled.Any(id=>!roots.Contains(id))',H)
  self.assertIn('result!=expected',H)
