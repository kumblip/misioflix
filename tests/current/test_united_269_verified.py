"""Static source contracts; execution of server fixtures belongs to .NET CI."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services'; W=ROOT/'Web'
class UnitedVerified(unittest.TestCase):
 def test_no_change_path_verifies_before_projection(self):
  store=(S/'UnitedCatalogStore.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text();project=store.split('private async Task<(Snapshot Current, Snapshot? Previous)> ProjectAsync',1)[1]
  self.assertLess(project.index('await verifyUnchanged(proof,cancel)'),project.index('await readCurrentAuthorizedProjection(cancel)'))
  self.assertIn('return (next,previous)',project)
  for term in ('UnitedExternalStamp(uid)','GetHomeLibrariesAsync','AuthenticatedUserAsync','ReadResumeAsync','previous.Memberships','previous.Files','EnableImages=false','PageDigest(path,items)','if(path==check.CheckPath)input.Remember'):
   self.assertIn(term,proof)
  self.assertIn('input.Take(path)??await GetJsonAsync',proof)
  self.assertIn('fullCheck?null:',(S/'MisioFlixUnitedCatalog.cs').read_text())
 def test_shared_disk_has_only_whitelisted_technical_fields(self):
  disk=(S/'UnitedCatalogDisk.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text();fields=disk.split('TechnicalFields=new',1)[1].split('private static (string Technical',1)[0]
  for term in ('"library_ids"','"userRating"','"watchStatus"','"rating"','"plannedAt"','"localWatch"','"favorite"','"watch_status"','"profile"','"history"','"member_ids"'):
   self.assertNotIn(term,fields)
  for term in ('PRIMARY KEY(server,item,content_hash)','Digest(reconstructed)==rowHash','Digest(common)==commonHash','Build(scope,new(scope,h.RootElement,rows),cancel,materialize:false,storedViews:externalViews)','DatabaseWarningBytes','FOREIGN KEY(server,profile)'):
   self.assertIn(term,disk)
  self.assertIn('ClearDatabase()',store)
 def test_mutation_and_connection_read_share_united(self):
  home=(W/'home.js').read_text();local=(W/'local-watch.js').read_text();mal=(W/'mal.js').read_text();views=(W/'united-views.js').read_text()
  self.assertIn('pending=Promise.resolve(markUnitedDirty())',home);self.assertIn('if(event.detail?.unitedCommitted===true)return;',home)
  self.assertIn('const missing=unitedCommitted?unified.missing:ids',local);self.assertIn('MisioFlixUnitedMutationRead?.(ids,who.token,action,true)',local)
  self.assertIn("MisioFlixUnitedOwnedRead?.('/mal/connection/local',token())",mal);self.assertIn("case '/mal/connection/local':return header().malConnection",views)
  self.assertIn('currentSessionScope=scope',mal)
 def test_event_clock_and_nfo_memo(self):
  clock=(S/'MisioFlixUnitedChanges.cs').read_text();catalog=(S/'MisioFlixCatalogService.cs').read_text();history=(S/'MisioFlixWatchHistoryService.cs').read_text()
  for term in ('ItemAdded','ItemUpdated','ItemRemoved','OnUserUpdated','UserDataSaved','ItemsAddedToCollection','ItemsRemovedFromCollection'):
   self.assertIn(term+'+=',clock);self.assertIn(term+'-=',clock)
  self.assertIn('UnitedSourceClock.TouchProfile(profile,root)',history);self.assertIn('UnitedSourceClock.TouchProfile(user,root)',history)
  self.assertIn('trace.Nfos.TryGetValue',catalog);self.assertIn('PhysicalMemberships.GetValueOrDefault(item.Id)',catalog)
 def test_reuse_is_generation_and_profile_bound(self):
  project=(S/'MisioFlixUnitedCatalog.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text();catalog=(S/'MisioFlixCatalogService.cs').read_text()
  self.assertIn('input.Prepare(before)',project);self.assertIn('if(stamp is null||value!=stamp)Clear()',proof)
  self.assertIn('accessClock.Active}:{accessClock.Shared}:{accessClock.Profile}',project)
  self.assertIn('sourceEpoch.Shared!=finalEpoch.Shared',project)
  self.assertIn('CheckHistoryStamp();',project);self.assertIn('if(user!=Profile)throw new UnauthorizedAccessException',project)
  self.assertIn('UnitedSeasons(united,',catalog)
 def test_manual_plan_patch_never_rebuilds_or_grants_access(self):
  project=(S/'MisioFlixUnitedCatalog.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text();store=(S/'UnitedCatalogStore.cs').read_text();clock=(S/'UnitedSourceClock.cs').read_text();history=(S/'MisioFlixWatchHistoryService.cs').read_text();catalog=(S/'MisioFlixCatalogService.cs').read_text()
  self.assertIn('SetWatchlist(user,id,add,manual:true)',catalog)
  self.assertIn('if(manual)UnitedSourceClock.TouchManualWatchlist(user,root);else UnitedSourceClock.TouchProfile(user,root)',history)
  self.assertIn('Profiles[id]=ManualWatchlists[id]=++sequence',clock)
  self.assertIn('Profiles[id]=NonManualProfiles[id]=HistoryProfiles[id]=++sequence',clock)
  self.assertIn('clock.ManualWatchlist==previous.ManualWatchlist',proof)
  self.assertIn('UnitedExternalStamp(uid,true)!=previous.ManualIndependent',proof)
  self.assertIn('VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,expected,cancel)',proof)
  self.assertIn('UnitedSourceClock.Current(scope.Profile)!=clock',proof)
  self.assertIn('accessClock.ManualWatchlist!=endClock.ManualWatchlist',project)
  block=store.split('private static Snapshot? PatchWatchlist',1)[1].split('private static UnitedCatalogPacket Full',1)[0]
  self.assertIn('Require(patch.Scope==scope',block);self.assertIn('if(!entries.TryGetValue(id,out var old))continue',block)
  self.assertIn('row.Remove("plannedAt")',block);self.assertIn('long bytes=previous.WireBytes',block)
  self.assertNotIn('readCurrentAuthorizedProjection',block);self.assertNotIn('ReadAsync(',block)
  exchange=store.split('private async Task<(Snapshot Current, Snapshot? Previous)> ProjectAsync',1)[1]
  self.assertLess(exchange.index('await patchWatchlist(patchProof,cancel)'),exchange.index('await readCurrentAuthorizedProjection(cancel)'))
 def test_no_downgrade_of_full_check_or_mixed_mutation(self):
  project=(S/'MisioFlixUnitedCatalog.cs').read_text();home=(W/'home.js').read_text();local=(W/'local-watch.js').read_text()
  self.assertIn('cancel,credential,external is null,async ct=>',project)
  self.assertIn(':{external}:{fresh}:{fullCheck}',project)
  self.assertIn('if(fullCheck&&!state.pendingFullCheck)',home)
  self.assertIn('if(!state.strongPending)',home)
  self.assertIn('const wasApplying=unitedApplying;unitedApplying=true',home)
  self.assertIn('missingBefore.filter(id=>!u.store.get(id))',home)
  self.assertIn('encodeURIComponent(missing.join',local)
  self.assertIn("r.kind==='native'&&source.has(r.id)",local)
if __name__=='__main__':unittest.main()
