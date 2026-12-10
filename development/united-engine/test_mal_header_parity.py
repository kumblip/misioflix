from pathlib import Path
import re
root = Path(__file__).resolve().parents[2]
production = (root / "src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixMalService.cs").read_text()
prototype = (root / "development/united-engine/HeaderComposition.cs").read_text()
def fields(text, name):
    return re.sub(r"\s+", "", re.search(r"record " + name + r"\(([^)]*)\)", text).group(1)).replace("=null", "")
assert fields(production, "MalEntry") == fields(prototype, "WireMalEntry")
print("PASS: original MAL entry hash field order and types preserved")
