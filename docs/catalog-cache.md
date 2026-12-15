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
