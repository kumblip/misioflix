# MisioFlix 0.4.271.0 — United Database

Wtyczka dla Jellyfin 12.4 (.NET 10). Natywny interfejs WWW, biblioteki i karuzele, wyszukiwarki, NFO anime, oceny, historia i rundy oglądania, MAL, watchlista oraz personalizacja urządzeń.

## Kod
- `src/Jellyfin.Plugin.MisioFlix/` — wtyczka i osadzone zasoby WWW.
- `tests/current/`, `tests/watch-rounds/` — utrzymywane testy funkcjonalne, uruchamiane przez dotychczasowe CI.
- `tools/` — budowanie, numeracja, pakowanie, manifest i generator normalizacji tekstu United (nieuruchamiany przez CI).
- `.github/workflows/` — oryginalny proces budowania i automatycznej publikacji z wersji 268.
- `meta.json`, `manifest.json` — metadane wtyczki oraz repozytorium Jellyfin.
- `Jellyfin_Wlasny_CSS.txt`, `zrobionepozamisioflixem.txt` — osobne notatki o personalizacji Jellyfin poza wtyczką; nie są instalowane ani wykonywane przez MisioFlix.

## Wdrożenie
Zob. [BUDOWANIE.md](BUDOWANIE.md) oraz [WDROZENIE_UNITED_271.md](WDROZENIE_UNITED_271.md). Zachować stare bazy, historię, ustawienia i kopię poprzedniej DLL. Nie kasować danych Jellyfin/NAS w celu oczyszczenia repozytorium. Do wydania na GitHub należy przesłać źródła razem z ukrytym `.github`. Automatyczne publikowanie z `main` działa po zaliczeniu standardowych testów i kompilacji, jeżeli numer wersji nie został już opublikowany.

## Stan United
SQLite na serwerze, IndexedDB na urządzeniu, wspólne metadane i indywidualne dane profili, oddzielne indeksy karuzel. Aktualizacje przyrostowe, trzygodzinna retencja RAM, archiwum MAL i migracja danych z dotychczasowych magazynów. Czas karuzel czasowych: Europe/Warsaw.

To roboczy kod 271, nie gotowa DLL. Nie potwierdzono lokalnie kompilacji C#, działania na rzeczywistym Jellyfinie, migracji danych ani całkowitego zużycia RAM. Globalny odczyt Jellyfin i materializacja wszystkich konfiguracji karuzel są nadal częściowe; zob. [ETAP_1_KARUZELE_271.md](ETAP_1_KARUZELE_271.md). Odczyty natywne ograniczone do potrzebnego zakresu i migratory pozostają celowo. Nie ma dodatkowej instalacji przeglądarki w CI.
