from pathlib import Path
root = Path(__file__).resolve().parents[2]
original = (root / "src/Jellyfin.Plugin.MisioFlix/Services/UnitedCarouselIndex.cs").read_text()
prototype = (root / "development/united-engine/FamilyViews.cs").read_text()
def section(a,b):
    return original[original.index(a):original.index(b, original.index(a))]
for a,b in [
    ("    private static JsonElement CGet(", "    private static string[]? CarouselMembers("),
    ("    private static bool CCustom(", "    // Rules are in the same profile header"),
    ("        var seasons=rows.Values.Where(", "        var index=new Dictionary<string,string>"),
]:
    assert section(a,b) in prototype, f"Production predicate changed: {a}"
rules = section("        // Precompute native library eligibility once.", '        if(CGet(rules,"customCarousels")')
rules = rules.replace('                    var oldLanguages=CStrings(CGet(priorRules,"genreLanguages"),canonicalKey);\n','').replace(',languages.SequenceEqual(oldLanguages,StringComparer.Ordinal)','')
assert rules in prototype, "Production library/genre predicates changed"
print("PASS: original carousel predicates and family context preserved")
