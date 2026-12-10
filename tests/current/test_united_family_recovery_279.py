from pathlib import Path
import unittest
S=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix/Services'
class United279(unittest.TestCase):
    def setUp(self):
        self.family=(S/'MisioFlixUnitedFamily.cs').read_text()
        self.proof=(S/'MisioFlixUnitedProof.cs').read_text()
        self.clock=(S/'UnitedSourceClock.cs').read_text()
        self.diag=(S/'MisioFlixDiagnostics.cs').read_text()
    def test_only_authenticated_scoped_private_rejection_enables_recovery(self):
        f=self.family
        self.assertIn('var recovering=!scoped&&attemptedScopedSources&&family.UnexpectedRoots.Count>0;',f)
        self.assertLess(f.index('if(allowed&&UnitedSourceClock.Current'),f.index('attemptedScopedSources=true'))
        self.assertLess(f.index('attemptedScopedSources=true'),f.index('var recovering='))
        self.assertIn('MetadataItems=metadataItems,Recovering=recovering',f)
        self.assertIn('if(family?.Recovering==true&&(scopedPages is not null||coldPages is not null||parallelPages||family.MetadataItems is not null))return false;',self.proof)
    def test_identity_metadata_and_structure_remain_rejections(self):
        p=self.proof
        self.assertIn('now.Root!=old.Root||now.Type!=old.Type',p)
        self.assertIn('(family.Recovering||unexpectedPrivate)&&now.MetadataHash!=old.MetadataHash',p)
        self.assertIn('now.UserHash!=old.UserHash&&!family.Roots.Contains(now.Root)',p)
        self.assertLess(p.index('input.Mark("unitedFamilyUnexpectedIdentityChanged")'),p.index('family.UnexpectedRoots.Add(now.Root)'))
        self.assertLess(p.index('input.Mark("unitedFamilyUnexpectedMetadataChanged")'),p.index('family.UnexpectedRoots.Add(now.Root)'))
        self.assertIn('if(!family.Recovering){input.Clear();return false;}',p)
        self.assertIn('input.Mark("unitedFamilyPageStructureChanged");input.Clear();return false;',p)
    def test_full_coverage_and_original_live_rows_before_scope_expands(self):
        p=self.proof
        a=p.index('if(!family!.Seen.SetEquals(previous.NativeRows.Keys))')
        b=p.index('UnitedFamilyRecovery.Expand(family.Roots,family.UnexpectedRoots,known)')
        c=p.index('family.Roots.UnionWith(family.UnexpectedRoots)')
        self.assertLess(a,b);self.assertLess(b,c)
        self.assertIn('foreach(var items in recoveryPages)foreach(var item in items.EnumerateArray())',p)
        self.assertIn('!expanded.SetEquals(family.Selected.Keys)',p)
        self.assertIn('recoveryChars>16L*1024*1024',p)
        self.assertIn('family.UnexpectedRoots.Count>UnitedSourceClock.MaxPatchRoots',p)
        self.assertIn('affected.Count>UnitedSourceClock.MaxPatchRows',self.clock)
    def test_expanded_scope_rebuilds_every_dependency_and_preserves_audit(self):
        f=self.family;p=self.proof
        self.assertLess(f.index('source=BuildSource(affected);',f.index('if(recovering)\n')),f.index('var historyRoots='))
        self.assertIn('parent!=previous.NativeRows[id].Root',f)
        self.assertIn('!affected.SetEquals(family.Selected.Keys)',f)
        self.assertIn('var membershipRows=scopedPages is null?previous.Memberships.AsEnumerable()',p)
        self.assertIn('previous.Files.All(x=>UnitedFile(x.Key)==x.Value)',p)
        self.assertIn('if((scoped||recovering)&&await UnitedStartupPolicyAsync',f)
        self.assertIn('if((scoped||recovering)&&(UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||caller.Headers.Authorization.ToString()!=auth))',f)
        self.assertIn('FullAuditAt=scoped?previous.FullAuditAt:DateTimeOffset.UtcNow',f)
        self.assertIn('if(recovering&&!recoveryPrepared)input.Mark("unitedFamilyRecoveryRejected");',f)
    def test_bounded_and_fail_closed(self):
        c=self.clock
        for x in ('roots.Count is 0 or >UnitedSourceClock.MaxPatchRoots','!known.TryGetValue(root,out var row)','row.Root!=root','row.Type is not ("Movie" or "Series")','known[row.Root].Type!="Series"','roots.IsSubsetOf(affected)?affected:null'):
            self.assertIn(x,c)
        self.assertEqual(self.family.count('VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,expected,cancel,family:family)'),1)
    def test_new_diagnostics_are_registered_and_do_not_leak_identifiers(self):
        for name in ('unitedFamilyUnexpectedIdentityChanged','unitedFamilyUnexpectedMetadataChanged','unitedFamilyUnexpectedPrivateChanged','unitedFamilyRecoveryAttempt','unitedFamilyRecoveryLimit','unitedFamilyRecoveryCoverageRejected','unitedFamilyRecoveryRejected','unitedFamilyRecoveryVerified','unitedFamilyRecoveryPrepared','unitedFamilyRecoveryExtraRoots','unitedFamilyRecoveryRows'):
            self.assertIn('"'+name+'"',self.diag)
            self.assertIn('"'+name+'"',self.family+self.proof)
