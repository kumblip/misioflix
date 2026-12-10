# United 0.4.271.0 — etap 1, kolejne poprawki

Paczka kumulacyjna względem 0.4.268.0. Nie instalować produkcyjnie. Stare bazy pozostają nienaruszone.

## Zmiany
- Własne indeksy każdego profilu (klucz serwer, profil, karuzela), osobna tabela `profile_carousel_views` w istniejącej SQLite. Zapis zmienionych indeksów i rewizji w tej samej transakcji; brak dodatkowych kopii metadanych. Zapis kompaktowy: lista ID lub bitmapa względem uporządkowanych ID autoryzowanego katalogu.
- Serwerowe indeksy bibliotek, obsługiwanych karuzel gatunkowych i własnych, w tym czasowe. Zmiany sezonu uwzględniają serię nadrzędną. Czas cywilny Europe/Warsaw; pełne 24 godziny dla dni od oglądania. Worker czasowy co 15 sekund nie pobiera ponownie Jellyfin.
- Klient wybiera członków po ID z mapy wspólnych rekordów, zachowując kolejność i chwilowe filtry. Zmiana nazwy/sortowania/ukrycia nie zmienia członkostwa. Zmiana filtra unieważnia stary indeks. Przy braku zgodnego indeksu obowiązuje dotychczasowy filtr lokalny, nie pusta karuzela.
- Opcjonalny worker źródłowy dla przygotowanych profili: zdarzenia wspólne i indywidualne, grupowanie zmian, maksymalnie jedna projekcja naraz, ponowienie po błędzie; publikacja po kontroli tożsamości serwera, profilu i rewizji. Przestarzała generacja nie powinna zatwierdzić transakcji. Usunięte konta nie są planowane (historia zachowana).
- Worker źródłowy wymaga klucza API Jellyfin w zmiennej środowiskowej NAS `MISIOFLIX_UNITED_SERVICE_API_KEY` (32 znaki hex). Używa wyłącznie skonfigurowanego adresu loopback HTTP. Nie zapisuje klucza w bazie ani w logach. Bez klucza nie wykonuje odczytów źródłowych w tle. Status w ustawieniach rozróżnia skonfigurowanie klucza i aktualność przygotowanych profili. Skonfigurowanie klucza nie potwierdza jego ważności ani uprawnień. Klucza nie należy umieszczać w ZIP, repozytorium lub logach.

## Testy i ograniczenia
- 733 testy Python i 152 skrypty Node.js zaliczone w środowisku roboczym; test SQLite sprawdza izolację, integralność i rollback indeksów, test Node zmianę definicji, kosmetyczne zmiany, wygaśnięcie i zakres profilu. Dodano test C# odrzucenia spóźnionego zapisu przed zatwierdzeniem; NIE uruchomiono go (brak SDK).
- Nie zweryfikowano kompilacji C# / .NET 10, prawdziwej IndexedDB (blokada środowiska) ani rzeczywistej integracji Jellyfin. Worker źródłowy może nadal wykonywać pełny autoryzowany odczyt profilu; nie jest to selektywny odczyt wszystkich źródeł. Wymaga potwierdzenia z kluczem usługi na testowym serwerze.
- Nie wszystkie indeksy da się obecnie materializować: pozostają limity definicji, starsze niekompatybilne biblioteki i nieobsługiwane definicje. Chwilowe filtry i sortowanie pozostają na urządzeniu. Etap 1 nie jest w całości zakończony.
- Etap 2 (globalny odczyt Jellyfin) i etap 3 (fizyczne usunięcie starych implementacji) nie zostały dokończone; pozostają w stanie z Preflight.

## Dodatkowa korekta — transport indeksów poza nagłówkiem
- Indeksy nie są już częścią ograniczonego nagłówka. Pełna odpowiedź przesyła indeksy osobno; odpowiedź różnicowa zawiera tylko zmienione i usunięte indeksy. Manifest SHA-256 w nagłówku wiąże zestaw z rewizją; klient sprawdza poprawność członków względem autoryzowanych rekordów. SQLite i IndexedDB przechowują osobne rekordy indeksów, zapis różnicowy nie kopiuje niezmienionych indeksów. Stary format nagłówka jest odczytywany wyłącznie w celu zgodności danych United.
- Limity bezpieczeństwa: 32 MiB i 16384 indeksy na zestaw; 64 MiB łącznie dla projekcji serwerowej, obowiązuje też budżet klienta. Przekroczenie limitu jest błędem, a nie cichym pominięciem indeksów. Nie jest to nieograniczona materializacja.
- Dopasowano normalizację gatunków do reguł ECMAScript (NFD, usunięcie znaków 0300–036f, polska konwersja na małe litery, trim) również dla znaków spoza alfabetu łacińskiego. Generator tabel Unicode jest w tools/generate_united_carousel_unicode.cjs; test C# pozostaje do uruchomienia.
- Nowe testy Node sprawdzają manifest, uprawnienia, błędną rewizję, dużą odpowiedź, zmianę i usunięcie indeksu oraz selektywny zapis w symulacji IndexedDB. Wykonano 733 testy Python i 152 skrypty Node; wszystkie zaliczone.
- Kompilacja .NET 10 i prawdziwa IndexedDB nadal zablokowane. Aktualizacja bez klienta wymaga rzeczywistego testu usługi Jellyfin i konfiguracji klucza. Etapy 2–3 nie zostały rozpoczęte w tej korekcie. Nie instalować produkcyjnie.
