from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services'
class United277(unittest.TestCase):
    def test_batch_is_bounded_and_each_original_digest_is_verified(self):
        code=(S/'MisioFlixUnitedProof.cs').read_text()
        for part in ('membershipRows.Chunk(192)', 'ItemIds=ids,Recursive=true,EnableTotalRecordCount=false', 'requested.Contains(item.Id)', 'foreach(var (id,hash) in batch)', 'item=_library.GetItemById(id)', 'if(item is null){input.Clear();return false;}', 'MembershipDigest(item.Path,memberships)!=hash', 'family.PhysicalMemberships[id]=memberships', 'ViewsDigest(finalViews)==previous.Views&&UnitedExternalStamp(uid)==expectedExternal'):
            self.assertIn(part,code)
    def test_header_reuse_only_on_exact_durable_delta_and_exact_raw_mal(self):
        disk=(S/'UnitedCatalogDisk.cs').read_text(); delta=(S/'UnitedCatalogDiskDelta.cs').read_text()
        for part in ('diskRevision==previous.Revision','if(!delta)previous=null','previous!.HeaderJson==snapshot.HeaderJson','SplitDatabaseHeader(snapshot.HeaderJson,before,previous?.HeaderJson)', 'PutColdEvidence(db,tx,server,profile,snapshot)', 'tx.Commit();Time("unitedSaveCommit")'):
            self.assertIn(part,disk)
        self.assertIn('oldMal.GetRawText()==newMal.GetRawText()',delta)
        self.assertIn('if(ReferenceEquals(next.Mal,before?.Mal))return;',delta)
    def test_diagnostics_fixed_allowlists(self):
        diag=(S/'MisioFlixDiagnostics.cs').read_text(); disk=(S/'UnitedCatalogDisk.cs').read_text()
        for name in ('unitedSaveGate','unitedSaveOpen','unitedSaveSplitHeader','unitedSaveProfile','unitedSaveRows','unitedSaveHeader','unitedSaveCarousels','unitedSaveEvidence','unitedSaveCommit'):
            self.assertIn('"'+name+'"',diag);self.assertIn('Time("'+name+'")',disk)
        web=(ROOT/'Web/diagnostics.js').read_text()
        for name in ('persistPrepare','persistTransaction'): self.assertIn("'united."+name+"'",web)
    def test_empty_store_optimization_keeps_normal_reference_validation(self):
        code=(ROOT/'Web/united-catalog.js').read_text()
        self.assertIn('if(!delta)requests.push([s.rows.count(),n=>emptyRows=n===0])',code)
        self.assertIn('emptyRows&&new Set(prepared.changed.map(x=>x.row.id)).size===prepared.changed.length',code)
        self.assertIn('else adjustReferences(s,oldRows,prepared.changed,safe)',code)
        self.assertIn("s.rows.index('byShared').count(key)",code)
