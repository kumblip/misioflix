# Testy MisioFlix

## Aktywny zestaw

```bash
npm install --no-save --no-package-lock --ignore-scripts --no-audit --no-fund postcss@8
python3 tools/sync_version.py
node --check src/Jellyfin.Plugin.MisioFlix/Web/client.js
node --check src/Jellyfin.Plugin.MisioFlix/Web/home.js
python3 tools/run_tests.py
dotnet run --project tests/watch-rounds/WatchRounds.csproj --configuration Release
dotnet publish src/Jellyfin.Plugin.MisioFlix/Jellyfin.Plugin.MisioFlix.csproj --configuration Release --output build/publish
python3 tools/package.py
```

Wymagania: Python 3, Node.js, .NET SDK 10. Runner uruchamia testy `test_*.py` i `*.cjs` z `tests/current/`. Zestaw C# jest osobnym krokiem. Build na `main` i gałęzi roboczej uruchamia testy i tworzy artefakt, a workflow wydania publikuje wyłącznie z `main` zgodnie z kontraktem numeracji.

Testy pod `tools/*_browser.py` korzystają z Playwright/Chromium i symulowanych API. Nie są automatycznie uruchamiane przez powyższy runner. Uruchamiaj odpowiednie scenariusze w środowisku wyposażonym w Chromium i Playwright; zachowaj zależności między ich fixture'ami. Historyczne testy wersji 0.4.1–0.4.19 przeniesiono do historii Git; aktualne regresje zachowują testy działających funkcji i kontrakty bezpieczeństwa MAL.

### Utrzymywane następcy testów Chromium

| Scenariusz | Aktualny skrypt |
|---|---|
| Biblioteka, dostęp do końca listy, wirtualizacja i izolacja kont | `tools/test_own_library_250_browser.py` |
| Diagnostyka, chwilowy brak tokenu, przeładowanie i prywatność | `tools/test_diagnostics_260_browser.py` |
| Start Home, opóźnione zależności i awaryjny powrót do Jellyfin | `tools/test_startup_254_browser.py` |
| Synchronizacja katalogu, odmowa dostępu i częściowa aktualizacja statusu | `tools/test_status_delta_256_browser.py` |

Starsze kopie powyższych scenariuszy są w historii Git. Wersję wydania, ABI i nazwy plików sprawdza wspólny kontrakt `tests/current/test_release_contract_093.py`; testy funkcjonalne nie muszą powtarzać tych samych asercji.

## Przed wydaniem

Sprawdź na rzeczywistym Jellyfinie aktualizację z wersji produkcyjnej, zachowanie danych i konfiguracji, ograniczone biblioteki, izolację kont, karuzele, wyszukiwanie, szczegóły, listę do obejrzenia, historię, kopie, MAL (brak automatycznego zapisu listy), odtwarzanie i powrót. Zmierz zimny/ciepły start oraz powrót z odtwarzacza w porównywalnych warunkach. Nie uznawaj testów syntetycznych za pomiar LAN.

Wyniki CI przypisuj do konkretnego commitu. Historyczne raporty testowe pozostają w [Git](https://github.com/kumblip/misioflix/tree/a30f4852e8d4daab3abd5ec4f7cc6a02e4f73f66).
