# MisioFlix 0.4.280.0 — United Clean (kandydat)

Wersja dla Jellyfin 12.4. Nie jest opublikowana przez samo umieszczenie tego pliku na gałęzi testowej.

## Zmiany

- Jeden autoryzowany katalog United dla propozycji, wyszukiwania i kart. Usunięcie spekulacyjnych zapytań propozycji i dodatkowej ścieżki gotowości listy do obejrzenia.
- Odłożone sortowanie niewidocznych karuzel; bez limitu liczby karuzel. Maksymalnie trzy równoległe odczyty.
- Odczyt rewizji, rekordów i zapisanych indeksów w jednej transakcji przy ponownym starcie; brak dodatkowej transakcji rewizji dla świeżej pustej bazy.
- Usunięcie ocen społeczności z reguł karuzel; pozostają osobiste oceny Jellyfin i MAL. Starsze sortowanie jest interpretowane jako najnowsze, dawny zakres ocen społeczności jest pomijany.
- Kontrole dostępu do kart, szczegółów, nakładek, flag językowych, historii i edycji z użyciem istniejącej autoryzacji Jellyfin. Brak nowego systemu uprawnień.

## Przed publikacją

1. Potwierdzić, że `main` nadal wskazuje oczekiwaną bazę i że numer 0.4.280.0 jest wolny. Zielone wszystkie zadania CI dla dokładnego kandydata, w tym package-upgrade.
2. Zachować kopię konfiguracji i danych Jellyfin oraz wtyczki przy zatrzymanym serwerze. Zachować poprzednią paczkę. Nie kasować bazy ani IndexedDB.
3. Publikować wyłącznie po świadomej decyzji: push na main uruchamia workflow wydania. Nie zmieniać ręcznie produkcyjnego manifestu przed publikacją. Sprawdzić tag, ZIP, MD5, SHA-256 i wpis manifestu po wydaniu.
4. Zaktualizować wtyczkę, zrestartować Jellyfin i odświeżyć otwarte karty przeglądarki. Nowa wersja zasobów jest wstrzykiwana przez HTML. Już otwarte stare dokumenty mogą nadal używać dawnych endpointów do chwili odświeżenia.
5. Na docelowym serwerze sprawdzić Home, karuzele, wyszukiwanie, listę do obejrzenia, kontynuację, oceny i MAL oraz widoczność dla użytkownika z ograniczonym dostępem. Zmierzyć rzeczywisty telefon i bibliotekę użytkownika. CI używa 24 syntetycznych filmów; nie zastępuje testu produkcyjnego ani zewnętrznego MAL.

## Awaryjny powrót

Zatrzymać serwer przed wymianą plików. Powrót do 0.4.279.0 może przywrócić poprawione błędy kontroli dostępu — nie traktować go jako bezpiecznej wersji docelowej. Najpierw zabezpieczyć również stan po aktualizacji. Nie przywracać starej kopii danych w ciemno: utraciłoby to nowe oceny, listy i historię. Test CI sprawdza zamianę samych plików wtyczki, zachowanie danych zapisanych po aktualizacji oraz ponowny odczyt katalogu przeglądarki. Nie jest testem automatycznego downgrade'u przez instalator Jellyfin ani gwarancją dla każdego zestawu danych. W razie problemu ograniczyć dostęp do serwera i rozważyć naprawę w nowszym wydaniu.
