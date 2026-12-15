# Katalog techniczny na dysku (etap 1)

Jellyfin nadal jest jedynym autorytatywnym źródłem uprawnień, danych użytkownika oraz biblioteki.
Po starcie serwera MisioFlix jednorazowo przygotowuje istniejący kompaktowy indeks techniczny NFO (maks. 8192 obiektów na przebieg, 4 MiB szacowanego indeksu). Nie przechowuje pełnych XML w pamięci na potrzeby rozgrzewki. Odczyty użytkownika nadal sprawdzają uprawnienia oraz odciski plików. Nie zastępuje to jeszcze pełnego przygotowania katalogu Home.

## Opcjonalny NVMe

Administrator montuje osobny zapisywalny katalog na SSD NVMe **wewnątrz kontenera Jellyfin**, np. `/cache/misioflix-nvme`, i ustawia zmienną środowiskową:

```
MISIOFLIX_CATALOG_CACHE_DIR=/cache/misioflix-nvme
```

Ścieżka musi istnieć, być bezwzględna, mieć co najmniej 512 MiB wolnego miejsca i przejść próbę zapisu. Brak któregokolwiek warunku oznacza użycie dotychczasowego katalogu danych Jellyfin. Wtyczka nie rozpoznaje automatycznie fizycznego typu nośnika za montowaniem kontenera. Używaj osobnego katalogu dla każdej instancji Jellyfin.

Wybrana lokalizacja jest stała do restartu procesu; przy spadku wolnego miejsca poniżej 64 MiB zapisy pochodnych są pomijane, bez kasowania innych danych. Nie przenosimy bazy Jellyfin, historii, preferencji ani plików mediów. Istniejące pliki cache nie są migrowane. Nie ma SWAP ani mmap. Przy braku indeksu działa dotychczasowy odczyt na żądanie.

## Etap 2: wspólna projekcja Home

Jedna rozgrzewka pobiera natywny katalog filmów, seriali i sezonów, uzupełnia kompaktowy indeks NFO i zapisuje wspólny snapshot Home w `shared-home-v1` (maks. 8 MiB na plik). Zawiera identyfikatory, przynależność do bibliotek, gatunki, datę dodania, typ, powiązania sezonów, flagi językowe i identyfikator MAL z NFO. Nie zawiera danych użytkownika, tokenów ani zapamiętanych decyzji autoryzacji. Nie trzyma gotowej projekcji stale w RAM. Reset pełny usuwa również ten snapshot. Po zmianie konfiguracji lub rewizji językowej snapshot nie jest ważny.

Na tym etapie snapshot jest przygotowywany i zapisywany, lecz jeszcze nie jest używany do odpowiedzi HTTP. Potrzebne są aktualizacje po zmianach biblioteki i odczyt przecinający dane z bieżącym autoryzowanym katalogiem użytkownika. Log serwera wskazuje liczbę wierszy i faktyczne powodzenie zapisu.

## Etap 3: aktualizacje i ochrona odtwarzania

Zdarzenia Jellyfin ItemAdded/ItemUpdated/ItemRemoved dodają wyłącznie identyfikatory do kolejki (maks. 2048, duplikaty scalane). Zmiany filmu/sezonu/serialu przeliczają odpowiednie wiersze, serialu również jego aktualne i poprzednie sezony. Zdarzenia folderu i przepełnienie kolejki wymagają pełnego przygotowania. Zmiana konfiguracji lub indeksu językowego również unieważnia projekcję. Plik jest zapisywany atomowo po partii zmian; nie jest to zapis pojedynczych bajtów w pliku.

Przy aktywnej sesji odtwarzania Jellyfin (NowPlayingItem) ciężka praca jest odraczana, również w trakcie przygotowania. Dotyczy także Direct Play. Kontrola co 5 sekund nie skanuje biblioteki, ponowna próba po błędzie najwcześniej za 60 sekund. Nie jest to pomiar obciążenia CPU ani wykrywanie wszystkich procesów transkodowania poza sesjami Jellyfin. Snapshot nie jest jeszcze używany w HTTP.

## Etap 4: wykorzystanie w aktywnym Home

Istniejący endpoint `/api/catalog?light=true` używa gotowych wierszy wspólnej projekcji tylko po aktualnym Users/Me, Views i stronicowanym Items użytkownika. Nie używa pliku jako decyzji o dostępie. Każdy wiersz wymaga zgodności typu, widocznych bibliotek, klasyfikacji anime i (dla sezonu anime) bieżącego rodzica. Brak lub niejednoznaczność powoduje zwykłą projekcję konkretnego wiersza. Zmiana generacji podczas odczytu powoduje najwyżej jedno powtórzenie standardową ścieżką. Pełne wyszukiwanie i prywatne endpointy nie zmieniają zachowania.

Oszczędność dotyczy przede wszystkim ponownych odczytów członkostwa bibliotecznego i projekcji technicznej, w tym zwykłych sezonów pomijanych przez Home. Gatunki i daty zwykłych filmów/seriali pozostają bieżące z Items. Anime zachowuje aktualny odczyt kompaktowego NFO (nie wolno używać niezweryfikowanego mapowania MAL do zapisu Watchlist). Autoryzowany odczyt Items nadal trwa; nie jest to gwarancja startu w 2 s. Diagnostyka workCounts: sharedHomeReadyReads, sharedHomeUnavailableReads, sharedHomeRowsReused, sharedHomeRowsFallback, sharedHomeNfoChecks, sharedHomeRaceFallback.
