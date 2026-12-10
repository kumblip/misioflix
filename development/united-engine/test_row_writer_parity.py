from pathlib import Path
root = Path(__file__).resolve().parents[2]
src = root / "src/Jellyfin.Plugin.MisioFlix/Services"
dev = root / "development/united-engine"
disk = (src / "UnitedCatalogDisk.cs").read_text()
delta = (src / "UnitedCatalogDiskDelta.cs").read_text()
store = (src / "UnitedCatalogStore.cs").read_text()
codec = (dev / "ProjectionRowCodec.cs").read_text()
def section(s,a,b):
    return s[s.index(a):s.index(b,s.index(a))]
assert section(disk,"    private static readonly HashSet<string> TechnicalFields","    // One SQLite database").replace("private static (string Technical,string Personal) SplitRow","internal static (string Technical,string Personal) SplitRow").replace("private static string JoinRow","internal static string JoinRow") in codec
assert section(delta,"    private static readonly string[] RelationFields","    private static Dictionary<string,List<DatabaseRelation>> ReadRelations").replace("private sealed record DatabaseRelation","internal sealed record DatabaseRelation").replace("private static (string State,List<DatabaseRelation> Links) SplitRelations","internal static (string State,List<DatabaseRelation> Links) SplitRelations").replace("private static JsonObject RestoreRelations","internal static JsonObject RestoreRelations") in codec
assert section(store,"    private static string Canonical(JsonElement element)","    private static Snapshot Build(") in codec
assert section(disk,'    internal const string DatabaseDdl = """','    private const int MaxColdEvidenceBytes') in (dev / "ProductionRowFixture.cs").read_text()
print("PASS: production row codec and schema preserved")
