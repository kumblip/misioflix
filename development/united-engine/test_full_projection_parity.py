from pathlib import Path
import re
root = Path(__file__).resolve().parents[2]
src = root / "src/Jellyfin.Plugin.MisioFlix/Services"
store = (src / "UnitedCatalogStore.cs").read_text()
car = (src / "UnitedCarouselIndex.cs").read_text()
dev = (root / "development/united-engine/FullProjectionCodec.cs").read_text()
def section(s,a,b):
    return s[s.index(a):s.index(b,s.index(a))]
build = section(store,"    private static string Digest(","    internal static bool AdvanceLanguageHeader(")
build = build.replace("Snapshot? previous=null,bool materialize=true,IReadOnlyDictionary<string,string>? storedViews=null)","Snapshot? previous=null,bool materialize=true,IReadOnlyDictionary<string,string>? storedViews=null,DateTimeOffset? at=null)").replace("MaterializeCarouselHeader(headerJson,rows,entries,cancel,previous)","MaterializeCarouselHeader(headerJson,rows,entries,cancel,previous,at)")
assert build in dev
carousel = section(car,"    internal const int MaxCarouselBytes","    private static Snapshot RefreshCarouselSnapshot(")
carousel = re.sub(r"^    private static UnitedCarouselView\[\]\? ViewDelta.*\n","",carousel,flags=re.M)
assert carousel in dev
for field in ("Schema", "MaxRows", "MaxSnapshotBytes", "MaxHeaderBytes"):
    declaration = next(line for line in store.splitlines() if f"const " in line and f" {field} =" in line)
    assert declaration in dev
print("PASS: full production projection validation and materialization")
