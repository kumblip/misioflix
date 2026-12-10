# MisioFlix 0.4.274.0 — etap A: pierwszy odczyt gotowego United

**Kandydat testowy** na bazie pełnych źródeł 0.4.273.0, Jellyfin 12.4.0, .NET 10. Nie jest to instalacyjny ZIP z DLL. Ostatni potwierdzony punkt odniesienia United na NAS: 0.4.272.0.

## Dlaczego

- Raport 21 (273, wyczyszczony wyłącznie cache przeglądarki): katalog 16 395 ms, `unitedStartupDisk` 0,72 ms, `unitedStartupAccess` 0 wywołań, `unitedStartupRejected` 1. Pełna projekcja 11 446 ms, zapis 4544 ms. Odrzucenie przed autoryzacją oznacza brak dostępnego poprawnego snapshotu, ale nie rozstrzyga, czy brakuje rekordu, pliku, czy odczyt zwrócił błąd.
- Raport 22: katalog `unchanged` 3209,9 ms — osobny etap B, bez zmian w 274.
- Raport 23: szybki start zakończył się sukcesem, lecz sam dostęp zajął 2970,8 ms. Późniejsza synchronizacja przy powrocie po odtwarzaniu trwała 14 847 ms; pełna projekcja 10 672 ms i zapis 2143 ms. Nie jest potwierdzone, na którym warunku odpadła aktualizacja różnicowa. Nie naprawiamy teraz osobno zachowania odtwarzacza.

## Zmiany

1. `MisioFlixUnitedStartup.cs`: w wyłącznie nieograniczonej ścieżce startu pobierane są wszystkie wymagane, autoryzowane ID i relacje, bez żądania `ChildCount` i `RecursiveItemCount`, których wynik nie był używany w tej ścieżce. Kontrola rzeczywistych kolekcji i dodatniego rozmiaru odznaki pozostaje. Ścieżka ograniczonych profili pozostaje bez zmian.
2. Partie 192 zamiast 128 ID, równolegle najwyżej trzy zapytania. Dla 2157 samych ID katalogowych: 17 -> 12 żądań (6 -> 4 fale). Rzeczywista liczba może być większa przez odcinki wznowienia i zakresy bibliotek. W razie HTTP 400/414 duża partia jest ponawiana w partiach do 128. Brak ID/duplikat, nieprawidłowa odpowiedź lub odmowa dostępu nadal odrzucają start.
3. Wykorzystanie polityki z pierwszego już uwierzytelnionego `Users/Me` tylko w tym samym żądaniu startowym. Nie ma cache uprawnień między żądaniami. Końcowy odczyt `Users/Me`, porównanie polityki, MAL, autoryzowanych widoków, relacji, rewizji SQLite i zegarów nadal są obowiązkowe.
4. Zmiana samego prawidłowego sufiksu `:audio:<revision>` nie jest już traktowana jak zmiana uprawnień. Prefiks konfiguracji i wszystkie pozostałe pola bibliotek muszą się zgadzać; stan metadanych zostanie uzgodniony przez istniejący mechanizm reconciliationPending.
5. Rozszerzenie opt-in diagnostyki: czasy autoryzacji, identyfikacji serwera, polityki, widoków, referencji, ID, relacji, ID w zakresie biblioteki, odznak kolekcji i końcowej polityki. Odróżnienie RAM hit/miss, brak pliku/profilu, błędy odczytu nagłówka/rekordów/walidacji, rozbieżność rewizji, odrzucenie dostępu oraz zmiana generacji. Rozróżnienie etapów nieudanego zapisu i klas błędów SQLite (bez komunikatów wyjątku, ścieżek, tokenów i identyfikatorów). Znaczniki braku/odrzucenia dowodu i próby/odrzucenia aktualizacji różnicowej. Liczniki zdarzeń to wystąpienia w agregacie diagnostyki, nie błędy API i nie gwarancja skutecznej synchronizacji.

## Granice zmian

- Nie zmieniono protokołu, schematu SQLite ani IndexedDB, magazynów historii i MAL, źródłowych operacji zapisu, zasad bezpieczeństwa, UI, odtwarzacza, mechanizmu rollbacku, workflow GitHub ani zależności. Nie wprowadzono trwałego grantu dostępu.
- Nie usunięto bezpiecznego fallbacku pełnej projekcji: jeśli brak prawidłowego trwałego snapshotu lub autoryzacja nie przejdzie, nie wolno wydać niezweryfikowanych danych. Dokładna przyczyna raportu 21 nie została potwierdzona; nowa diagnostyka ma ją rozstrzygnąć, a nie ukryć.
- Nie deklaruje się przyspieszenia na NAS, pełnego rozwiązania problemu po odtwarzaniu ani ukończenia etapu A. Brak lokalnego SDK .NET 10 i dostępu do Jellyfin/NAS. C# musi przejść normalne CI, łącznie z nowymi przypadkami w UnitedCatalogFixtures. Python i Node to istniejące testy, w tym statyczne, nie pełne testy integracji na NAS.

## Wdrożenie i pomiar

1. Zachować kopię źródeł/tagów, aktualny manifest repozytorium i spójną kopię danych NAS. Użyć pełnego archiwum jako źródeł. Nie zastępować nowszego `manifest.json` kopią roboczą z przekazania. Nie usuwać `.git` ani danych NAS. Nie zmieniać workflow. Najpierw build i test C# zgodnie z dokumentacją przekazania, następnie standardowa publikacja nowego tagu 0.4.274.0, jeżeli nie istnieje.
2. Zainstalować wyłącznie wynikowy ZIP DLL z release, zrestartować Jellyfin. Nie naciskać `Przygotuj bazę` ani nie usuwać cache serwera. Zachować istniejące United.
3. Po pierwszym uruchomieniu i kopii wydania wykonać test z wyłącznie wyczyszczonym cache przeglądarki: zamknąć wszystkie karty, odczekać 30 s, otworzyć ustawienia, włączyć diagnostykę, wejść na główną. Zapisać raport, gdy karuzele są używalne; osobno pomiar po późniejszym uzgodnieniu. Powtórzyć co najmniej trzy razy, z zachowaniem identycznych warunków. Test osobno na zwykłym profilu ograniczonym. Nie wymuszać pełnej synchronizacji w trakcie pomiaru.
4. Kryterium: gotowy katalog 1–2 s lub szybciej; brak rutynowego `unitedProjection`/`unitedSave` na krytycznej ścieżce pierwszego startu. `unitedStartupServed` musi być potwierdzony dla uprawnionej ścieżki. Zbadać wszystkie nowe metryki, TTFB, czas używalnych karuzel oraz późniejsze uzgodnienie. Brak przecieków po zmianie ACL/profilu/MAL i brak utraty historii.
5. Jeśli odrzucenie nastąpi przed `unitedStartupAccess`, porównać `unitedStartupRamMiss`, `unitedStartupRamHeadMiss`, `unitedDiskMissingFile`, `unitedDiskMissingProfile`, `unitedDisk*Failed`, `unitedDiskRevisionMismatch`, `unitedSqlite*`, `unitedSave*Failed`. Jeżeli odrzucenie nastąpi podczas dostępu, odczytać ostatnią osiągniętą fazę `unitedStartup*`. Dane i hasze nie są logowane.
6. Po zaakceptowaniu etapu A przejść do etapu B. Problem ponownego pełnego przeliczenia po odtwarzaniu pozostaje zapisany; można dodatkowo zebrać raport po filmie, w którym `unitedProofAbsent`/`unitedProofRejected` oraz `unitedPrivatePatchRejected` wskażą kierunek dalszej diagnozy.
