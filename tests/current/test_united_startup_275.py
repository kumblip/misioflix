from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class United275(unittest.TestCase):
    def test_scoped_positive_only_and_fallback(self):
        s=(ROOT/'Services/MisioFlixUnitedStartup.cs').read_text()
        self.assertIn('parent:lib,allowMissing:true',s)
        self.assertIn('live.TryGetValue(x.Key,out var row)&&row==x.Value',s)
        self.assertIn('verified.Contains(id)',s)
        self.assertIn('_library.GetCollectionFolders(local)',s)
        self.assertIn('parent:lib).ConfigureAwait(false);if(allowed is null)return false',s)
        self.assertIn('finalPolicy==policy',s)
        self.assertIn('UnitedSourceClock.Ticket(scope.Profile)==ticket',s)
    def test_diagnostics_are_registered(self):
        s=(ROOT/'Services/MisioFlixDiagnostics.cs').read_text()
        for name in ('unitedStartupDirectScope','unitedStartupPhysicalLookup','unitedStartupCollectionLookup','unitedStartupDirectEdges','unitedRequestNoRevision','unitedResponseChangedRows','unitedFamilySourcesRejected','unitedSourceResumeChanged','unitedScopeWait'):
            self.assertIn('"'+name+'"',s)
    def test_patch_rejections_and_wire_mode(self):
        s=(ROOT/'Services/MisioFlixUnitedCatalog.cs').read_text()
        self.assertIn('CountPacket(fast)',s);self.assertIn('CountPacket(packet)',s)
        self.assertIn('unitedResponseUnchanged',s)
        f=(ROOT/'Services/MisioFlixUnitedFamily.cs').read_text()
        self.assertIn('unitedFamilyExternalChanged',f);self.assertIn('unitedFamilySourcesRejected',f)
