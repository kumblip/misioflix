from pathlib import Path
import unittest

S=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix/Services'

class UnitedStartup281(unittest.TestCase):
    def test_decoration_reuses_only_current_request_native_rows(self):
        c=(S/'MisioFlixUnitedCatalog.cs').read_text()
        self.assertIn('DecorationClock=sourceEpoch',c)
        self.assertIn('Native.ContainsKey(id)&&item.Id==id',c)
        self.assertIn('current.Active&&current.Shared==captured.Shared&&current.Native==captured.Native',c)
        self.assertIn('decorationItems.Clear()',c)
        self.assertIn('capture.ForgetDecorationItem(id)',c)
        self.assertIn('var local=_library.GetItemById(id);if(local is null)throw new InvalidOperationException("United item removed during sync")',c)
        self.assertIn('finalViews=await GetHomeLibrariesAsync',c)
        self.assertIn('finalEpoch.Shared!=sourceEpoch.Shared' if False else 'sourceEpoch.Shared!=finalEpoch.Shared',c)
        self.assertNotIn('static readonly Dictionary<Guid,BaseItem> decorationItems',c)
    def test_view_waves_trace_in_original_order(self):
        c=(S/'MisioFlixUnitedCatalog.cs').read_text()
        p=(S/'MisioFlixUnitedProof.cs').read_text()
        self.assertIn('views.Chunk(input.Shared is null?3:1)',c)
        self.assertLess(c.index('await Task.WhenAll(first)'),c.index('TraceUnitedPage(ShelfPath(view,0)'))
        self.assertIn('offset=checked(offset+count)',c)
        self.assertIn('if(pending.IsCompletedSuccessfully)pending.Result.Dispose()',c)
        raw=p.split('private async Task<JsonDocument> ReadUnitedPageRawAsync',1)[1].split('private static JsonDocument TraceUnitedPage',1)[0]
        self.assertNotIn('UnitedSourceTrace.Current',raw)
if __name__=='__main__':unittest.main()
