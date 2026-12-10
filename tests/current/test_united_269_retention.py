from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class UnitedRetention(unittest.TestCase):
 def test_no_proof_expiry_or_five_minute_refresh(self):
  home=(ROOT/'Web/home.js').read_text();proof=(ROOT/'Services/MisioFlixUnitedProof.cs').read_text()
  self.assertIn('UNITED_REFRESH_MS=3*60*60*1000, UNITED_IDLE_MS=3*60*60*1000',home)
  self.assertNotIn('TimeSpan.FromMinutes(10)',proof)
  self.assertIn('VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,previous.External,cancel,parallelPages:true)',proof)
  self.assertIn('if(Date.now()-state.lastActivity>=UNITED_IDLE_MS)',home)
 def test_durable_deltas_are_scoped_and_validated(self):
  disk=(ROOT/'Services/UnitedCatalogDisk.cs').read_text();mal=(ROOT/'Services/MalArchiveEntryDisk.cs').read_text()
  for term in ('diskRevision==previous.Revision','Digest(reconstructed)==rowHash','Build(scope,new(scope,h.RootElement,rows),cancel,materialize:false,storedViews:externalViews)','tx.Commit()'):
   self.assertIn(term,disk)
  for term in ('entry.Account!=account','entry.BaseAsOf!=baseAsOf','ValidRow(entry.Id,entry.Row)'):
   self.assertIn(term,mal)
 def test_private_events_and_mal_frame_aliases(self):
  clock=(ROOT/'Services/UnitedSourceClock.cs').read_text();home=(ROOT/'Web/home.js').read_text();local=(ROOT/'Web/local-watch.js').read_text()
  self.assertIn('ProfileNotices.GetValueOrDefault(id)',clock)
  self.assertIn('MisioFlixUnitedMalAliases',home)
  self.assertIn('MisioFlixUnitedMalAliases?.([d.malId]',local)
  self.assertIn('if(ids.length)invalidateFamily(ids)',local)
