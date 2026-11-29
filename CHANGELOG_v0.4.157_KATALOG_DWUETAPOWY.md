# MisioFlix 0.4.157.0 — dwustopniowe ładowanie katalogu

Baza: 0.4.156.0, Jellyfin 12.4, .NET 10.0.

## Zmiany
- Home korzysta z `/MisioFlix/api/catalog?light=true`. Odpowiedź zawiera identyfikatory, rodzaje, przynależność do bibliotek, klasyfikację anime, powiązania sezonów, gatunki, datę dodania oraz flagi audio i napisów. Nie zawiera opisów, ocen, obrazów ani postępu.
- Ten sam mechanizm autoryzacji, klasyfikacji i pełnej paginacji; nie ograniczono puli produkcji. Dane gatunków anime nadal pochodzą z NFO.
- Po zainicjowaniu propozycji klient odczekuje 600 ms i przygotowuje pełne katalogi wyszukiwania, po jednej dostępnej bibliotece naraz, o ile karta jest widoczna, wyszukiwarka nie jest otwarta i nie trwa pobieranie kafelków lub statusów. Już rozpoczęta operacja nie jest przerywana, ale wyszukiwarka może współdzielić jej wynik. Brak wymuszonego odświeżania istniejących snapshotów: dotychczasowe reguły świeżości i ręczne odświeżanie pozostają bez zmian.
- Osobny klucz lekkiego katalogu w istniejącym cache. Pełny katalog nie zastępuje lekkich rekordów i nie wywołuje ponownego losowania ani renderowania karuzel.
- Nie pobieramy drugi raz pełnego katalogu globalnego. Pełna wyszukiwarka nadal korzysta z autoryzowanych zapytań ParentId, m.in. dla bibliotek mieszanych i anime. Te osobne zapytania mogą ponownie przejść przez część tych samych rekordów Jellyfina; współdzielą istniejący cache parsowania NFO i indeks językowy. Nie jest to całkowite wyeliminowanie powtórnych odczytów metadanych.
- Cache i zadania rozdzielone według użytkownika, serwera i rewizji konfiguracji. Zmiana kontekstu zatrzymuje dalsze zadania, a spóźniona odpowiedź nie jest publikowana do bieżącego cache.
- Nie zmieniono CSS, plakatów, limitów 10/25, integracji MAL/SIMKL, statusów, natywnego odtwarzania ani workflow publikacji.

## Weryfikacja
`python3 tools/sync_version.py`, `node --check src/Jellyfin.Plugin.MisioFlix/Web/home.js`, `python3 tools/run_tests.py` — PASS: 624 testy Python, 82 skrypty Node.js. Nowe testy obejmują kolejność, jedno zadanie spekulacyjne, izolację lekkiego/pełnego katalogu, błędy, zmianę użytkownika oraz współdzielenie zapytań.
Brak .NET SDK i serwera Jellyfin w środowisku testowym; konieczne build GitHub Actions i potwierdzenie na NAS. Nie mierzono przyspieszenia ani transferu na rzeczywistych bibliotekach. Dotychczasowa metryka `catalog` nadal obejmuje oba typy zapytań, więc jej zbiorczej średniej nie należy utożsamiać z czasem pierwszego załadowania propozycji.

## Instalacja
Nadpisz pliki z tego ZIP w repozytorium wersji 156 (nie usuwaj innych plików), uruchom standardowy build i release, zaktualizuj wtyczkę, zrestartuj Jellyfin, odśwież klienta. W razie regresji wróć do 156. Offline Sync poza zakresem.
