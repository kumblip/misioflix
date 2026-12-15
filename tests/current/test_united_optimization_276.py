from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
S=ROOT/'Services'
class United276(unittest.TestCase):
    def test_local_lookup_skipped_only_after_live_positive_scope(self):
        code=(S/'MisioFlixUnitedStartup.cs').read_text()
        for term in ('if(native!=now.Type)return false;', 'native=="Folder"||libraryIds.Count==0||libraryIds.Any', '!direct.TryGetValue(lib,out var verified)||!verified.Contains(id)', 'if(needsLocal)', 'if(local is null)return false;', 'AnimeFolderMediaType(local!.Path)', 'if(direct.TryGetValue(lib,out var verified)&&verified.Contains(id))', '_library.GetCollectionFolders(local)', 'finalPolicy==policy', 'unitedStartupLocalSkipped'):
            self.assertIn(term,code)
        self.assertLess(code.index('if(needsLocal)'),code.index('local=_library.GetItemById(id)'))
    def test_abandon_obsolete_projection_only_and_retry_once(self):
        code=(S/'MisioFlixUnitedCatalog.cs').read_text()
        self.assertEqual(code.count('catch(UnitedProjectionSupersededException)'),1)
        self.assertIn('UnitedSourceClock.Current(user)!=accessClock||external is not null&&UnitedExternalStamp(uid)!=external',code)
        self.assertLess(code.index('throw new UnitedProjectionSupersededException()'),code.index('return BuildUnitedProjectionAsync(caller,origin,auth,uid,scope,input,ct)'))
        self.assertIn('accessClock.Shared!=endClock.Shared',code)
    def test_family_checks_one_observation_and_keeps_file_guards(self):
        code=(S/'MisioFlixUnitedFamily.cs').read_text()
        self.assertIn('observation!.Stamp(exceptFamily:true)!=previous.FamilyIndependent',code)
        self.assertIn('if(observation.Clock!=clock)',code)
        self.assertIn('if(!UnitedTrackedFilesMatch(previous,input))',code)
        self.assertIn('!trace.SourcesMatch(previous)||previous.Files.Any',code)
        self.assertIn('UnitedExternalStamp(uid,exceptFamily:true)!=previous.FamilyIndependent',code)
    def test_bounded_family_io_and_sequential_checks(self):
        code=(S/'MisioFlixUnitedProof.cs').read_text()
        self.assertIn('(scopedPages??previous.Pages).Chunk(family is null?1:3)',code)
        self.assertIn('foreach(var (path,check,items,raw) in replies)',code)
        self.assertIn('!family.Seen.Add(id)',code)
        self.assertIn('family.Seen.Count!=previous.NativeRows.Count',code)
        self.assertIn('UnitedTrackedFilesMatch(previous,input)',code)
        self.assertIn('ViewsDigest(finalViews)==previous.Views&&UnitedExternalStamp(uid)==expectedExternal',code)
    def test_diagnostics_fixed_names_no_source_payload(self):
        code=(S/'MisioFlixUnitedProof.cs').read_text(); diag=(S/'MisioFlixDiagnostics.cs').read_text()
        self.assertIn('internal UnitedExternalInputs? DiagnosticInputs',code)
        for name in ('unitedExternalMalArchiveChanged','unitedTrackedNfoChanged','unitedTrackedMediaChanged','unitedTrackedDirectoryChanged','unitedExternalConfigChanged','unitedFamilyGenerationRace','unitedProjectionSuperseded','unitedStartupLocalSkipped','unitedFamilyPageStructureChanged'):
            self.assertIn('"'+name+'"',diag)
    def test_browser_reuse_needs_exact_bytes(self):
        code=(ROOT/'Web/united-catalog.js').read_text()
        self.assertIn('old.id===e.id&&old.hash===e.hash&&old.json===e.json?old:parseEntry(e,subtle)',code)
        self.assertIn("need(checksum===e.hash,'United record checksum mismatch')",code)
        self.assertIn("subtle.digest('SHA-256',encoder.encode(e.json)).then(bytes=>parseVerifiedEntry(e,hex(new Uint8Array(bytes))))",code)
        self.assertIn('parseVerifiedEntry(e,sha256(e.json))',code)
        self.assertIn('checkRelations(entries,ids)',code)
        self.assertIn('await digest(manifest(headerHash,entries))===packet.revision',code)
        self.assertIn('phase("persistPrepare")',code);self.assertIn('phase("persistTransaction")',code)
