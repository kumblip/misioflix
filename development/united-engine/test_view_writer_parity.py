from pathlib import Path
root = Path(__file__).resolve().parents[2]
src = (root / "src/Jellyfin.Plugin.MisioFlix/Services/UnitedCarouselIndex.cs").read_text()
dev = (root / "development/united-engine/StoredViewWriter.cs").read_text()
a = src.index("    private static string[]? CarouselMembers(")
b = src.index("    private static bool CarouselDue(", a)
assert src[a:b] in dev, "Production packed view decoder changed"
print("PASS: packed carousel representation decoder preserved")
