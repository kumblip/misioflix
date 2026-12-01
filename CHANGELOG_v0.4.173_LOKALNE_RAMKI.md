# MisioFlix 0.4.173.0 — lokalne ramki Jellyfin

Baza: 0.4.172.0 STABLE (166 + poprawki 170–172), Jellyfin 12.4, .NET 10.

- Usunięcie aktywnej integracji SIMKL: paneli, ocen, połączeń, API, usług, automatycznej synchronizacji i zasobów webowych. Bez migracji ocen lub historii do Jellyfin.
- Filmy, seriale, sezony i odcinki: odczyt danych bieżącego użytkownika Jellyfin przez autoryzowane lokalne API. Różowa = nierozpoczęte, złota = rozpoczęte / częściowo obejrzane, zielona = ukończone. Brak danych nie jest uznawany za brak oglądania. NextUp bez pozycji nie oznacza postępu. Bez dodatkowej trwałej bazy oglądania.
- MAL dla anime i mechanizm bezpośredniego Play pozostają bez zmian. Cztery stany filtra propozycji.
- Stara rola biblioteki `simkl` jest odczytywana jako `other`, bez konieczności ponownego przypisywania ścieżek. Zapis konfiguracji utrwala nową rolę.

## Wdrożenie (obowiązkowe usunięcie plików)

Nałóż kompletne pliki z ZIP na kod 172. W katalogu głównym repozytorium wykonaj:

```sh
python tools/remove_retired_simkl.py
python tools/remove_retired_simkl.py --apply
python tools/run_tests.py
```

Pierwsze polecenie to podgląd. Drugie usuwa wyłącznie jawnie wymienione pliki źródłowe i stare testy, nie dotyka NAS-a. Zatwierdź również usunięcia w Git, np. `git add -A`, a potem commit i push. Jeśli korzystasz wyłącznie z przeglądarki GitHub, usuń pliki wymienione w `RETIRED` ręcznie. Samo nadpisanie ZIP-em nie wystarczy.

Po instalacji zrestartuj Jellyfin i odśwież przeglądarkę. Stare pliki tokenów oraz archiwum SIMKL na NAS pozostają nieużywane. Po wykonaniu kopii można ręcznie usunąć `<Jellyfin DataPath>/misioflix/simkl/`. Nie usuwaj całego katalogu `misioflix` ani plików bazy Jellyfin. Historyczne changelogi i testy spoza tests/current pozostają materiałem archiwalnym.

## Weryfikacja

539 testów Python i 74 skrypty Node.js. Nowe testy lokalnych ramek, izolacji użytkowników i autoryzacji; wycofane testy wyłącznie usuniętej funkcjonalności. Brak lokalnej kompilacji .NET i rzeczywistego serwera Jellyfin — kompilacja w CI oraz test NAS pozostają wymagane.
