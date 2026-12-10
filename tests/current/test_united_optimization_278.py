from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services'
class United278(unittest.TestCase):
    def test_selective_freshness_requires_complete_page_index(self):
        code=(S/'UnitedSourceClock.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text()
        for term in ('!affected.IsSubsetOf(known)','ids is null','!known.Contains(id)||!seen.Add(id)','seen.SetEquals(known)&&selected.Count>0'):
            self.assertIn(term,code)
        self.assertIn('internal Guid[]? NativeIds {get;init;}',proof)
        self.assertIn('NativeIds=page.NativeIds',proof)
        self.assertIn('!family.Seen.SetEquals(scopedPageIds!)',proof)
    def test_scope_and_live_access_before_selective_sources(self):
        code=(S/'MisioFlixUnitedFamily.cs').read_text()
        for term in ('!refreshMetadata&&!malHeader.HasValue&&!reconcileMalPlans&&metadataItems is null','clock.Shared==previous.SharedRevision','previous.DiagnosticInputs?.Stamp()==previous.External','age<=TimeSpan.FromHours(3)','UnitedSourceClock.ChangedRoots(scope.Profile,previous.ProfileRevision,clock)','scopedPolicy.Value.Unrestricted&&scopedPolicy.Value.Administrator','VerifyUnitedStartupAccessAsync(caller,origin,auth,uid,scope,baseline,null,cancel,','UnitedSourceClock.Current(scope.Profile)==clock&&UnitedExternalStamp(uid)==expected'):
            self.assertIn(term,code)
        self.assertLess(code.index('VerifyUnitedStartupAccessAsync'),code.index('scopedPages:pages,scopedPageIds:pageIds'))
        self.assertEqual(code.count('UnitedStartupPolicyAsync(origin,auth,scope.Profile,cancel).ConfigureAwait(false)!=scopedPolicy'),2)
    def test_fallback_keeps_full_source_verification_and_does_not_renew_audit_on_partial(self):
        code=(S/'MisioFlixUnitedFamily.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text()
        self.assertIn('if(!scoped)',code)
        self.assertIn('input.Clear();family=new UnitedFamilyInputs(roots,previous)',code)
        self.assertIn('VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous,expected,cancel,family:family)',code)
        self.assertIn('FullAuditAt=scoped?previous.FullAuditAt:DateTimeOffset.UtcNow',code)
        self.assertIn('scopedPages is null?family.Seen.Count!=previous.NativeRows.Count',proof)
        self.assertIn('scopedPages is null?previous.Memberships.AsEnumerable():previous.Memberships.Where',proof)
        self.assertIn('if(verified)previous.FullAuditAt=DateTimeOffset.UtcNow',proof)
    def test_diagnostics_cover_counts_and_phases(self):
        diag=(S/'MisioFlixDiagnostics.cs').read_text();family=(S/'MisioFlixUnitedFamily.cs').read_text();proof=(S/'MisioFlixUnitedProof.cs').read_text()
        for name in ('unitedSourcePagesRead','unitedSourceNativeRowsRead','unitedSourceMembershipRows','unitedFamilyAffectedRoots','unitedFamilyAffectedRows','unitedFamilyScopedPages','unitedFamilySkippedPages','unitedFamilyProjectedRows','unitedFamilyAccessCandidateRows'):
            self.assertIn('"'+name+'"',diag);self.assertIn('Work("'+name+'"',family+proof)
        for name in ('unitedFamilyScopedAccess','unitedFamilyScopedVerified','unitedFamilyScopedFallback','unitedFamilyScopedIndexUnavailable','unitedFamilyScopedIneligible'):
            self.assertIn('"'+name+'"',diag);self.assertIn('"'+name+'"',family)
