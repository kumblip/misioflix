# Wdrożenie testowe MisioFlix 0.4.175.0

1. Zabezpiecz działającą 0.4.173.0: DLL, meta.json i katalog danych MisioFlix. Nie usuwaj istniejących danych użytkowników, MAL ani konfiguracji.
2. Rozpakuj paczkę źródłową i skopiuj zawartość katalogu `misioflix-0.4.175.0/` do repozytorium (z ukrytym `.github/`). Użyj osobnej gałęzi do przeglądu zmian przed publikacją. Na `main` uruchomi się workflow build; można też użyć Run workflow. Nie uruchamiaj release przed udanym buildem i testem na serwerze.
3. GitHub Actions → **MisioFlix — build dla Jellyfin 12.4**. Sprawdź testy, harness historii, `dotnet publish` i pakowanie. Dopiero wygenerowany `MisioFlix_0.4.175.0_JF12.4.zip` jest paczką instalacyjną zawierającą DLL. Wydanie z release.yml może dostać kolejny wolny numer, jeśli 175 istnieje już na GitHubie. Manifest źródeł nie zawiera fikcyjnej sumy kontrolnej nowego wydania; istniejący workflow uzupełnia ją dopiero po kompilacji.
4. Zainstaluj wynik kompilacji zgodnie z dotychczasową procedurą wtyczki i zrestartuj Jellyfin. Nie instaluj ZIP-a źródeł w katalogu wtyczek. Sprawdź `MisioFlix/api/health`, wersję DLL i logi.
5. Test akceptacyjny: ukończony serial z co najmniej dwoma sezonami → rozpocznij powtórkę → potwierdź ramki i liczniki → ukończ odcinek → zmień urządzenie (ten sam użytkownik) → sprawdź zachowanie po restarcie → usuń z półki → wróć przez szczegóły. Sprawdź drugi użytkownik, film, ręczne odznaczenie oraz anime z MAL, w tym brak obniżenia licznika i brak automatycznego zapisu do MAL. 
6. W razie problemu wstrzymaj publikację, przywróć poprzednią DLL i konfigurację, zachowaj kopię nowej bazy do diagnostyki. Baza rund jest oddzielna od Jellyfin i MAL; starsza wersja nie potrzebuje jej do startu.

Szczegóły: `CHANGELOG_v0.4.175_HISTORIA_RUND.md`.
