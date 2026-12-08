# MisioFlix 0.4.255.0

Aktualizacja źródłowa z 0.4.254.0. Trzy zmiany wynikające z raportu 0.4.254.0: przełączniki statusu, koszt pierwszego otwierania własnych bibliotek, ponowne otwieranie katalogu. Bez zmian CSS, formatu plakatów, personalizacji, historii i zapisów oglądania.

## Indeks statusów oglądania
- Surowe, autoryzowane dane `recommendation-watch-status` współdzielone w pamięci w obrębie tożsamości serwer/użytkownik/sesja; 20 s ważności, maks. 30 tys. wpisów w cache. Nie są zapisywane w IndexedDB.
- Przygotowanie po zakończeniu początkowych odczytów Home, z odroczeniem podczas interakcji i pobierania kart. Bez spekulacji w ukrytej karcie lub przy Save-Data. Jedno przygotowanie na montowanie, bez cyklicznego pobierania indeksu.
- Karuzele propozycji, karuzele bibliotek i własne biblioteki korzystają z indeksu; popouty zachowują reguły zestawu, z którego zostały otwarte. Dotychczasowy resolver lokalnych rund/MAL pozostaje bez zmian. Nie zastępuje niezależnych odczytów statusów dekoracji kart.
- Zdarzenia rzeczywistej zmiany lokalnej/MAL, powrót widoczności, zmiana rejestru bibliotek, opuszczenie Home i zmiana sesji unieważniają indeks. Wcześniejsze odpowiedzi po unieważnieniu nie są publikowane. Zmiana na innym urządzeniu bez lokalnego zdarzenia może wymagać odświeżenia po wygaśnięciu indeksu lub powrocie do strony.

## Trwały kompaktowy katalog własnych bibliotek
- Osobna baza IndexedDB `misioflix-own-catalog-v1`. Klucz serwer/użytkownik/biblioteka, bez tokena. Do 6 katalogów, łącznie 12 MiB szacowanego rozmiaru tekstu UTF-16, do 10000 pozycji na katalog, maks. 14 dni. Limit nie ogranicza liczby pozycji wyświetlanych z API. Przechowywane są tylko pola porządkowania/filtrowania, w tym data ostatniego oglądania potrzebna do sortowania. Baza nie jest szyfrowana przez wtyczkę. Czyszczenie po wykrytym wylogowaniu; brak wyświetlania danych bez bieżącej autoryzacji.
- Dwa krótkie limity oczekiwania na otwarcie bazy i odczyt, po 400 ms. Brak IndexedDB/quota/błąd odczytu nie blokuje autoryzowanego pełnego odczytu.
- `POST /api/catalog/sync` wykonuje dotychczasowe kontrole użytkownika, widoczności biblioteki i odczytu Items. Dla własnego katalogu pomija pola opisowe, obrazy, liczniki i sezony, które nie są używane w siatce. Zachowuje źródło NFO tytułu, alternatywnych nazw, roku i gatunków oraz wspólny indeks językowy. Plakaty/karty nadal hydratuje `/home/library-cards`, ze sprawdzeniem członkostwa.

## Synchronizacja przyrostowa
- Serwer reklamuje możliwość synchronizacji w `/home/libraries`. Starszy kontrakt lub brak endpointu korzysta z istniejącego GET katalogu. Nie ma fallbacku do niezweryfikowanej pamięci dyskowej.
- Klient przesyła mapę znanych ID i SHA-256 zwróconych wcześniej przez serwer. Serwer odczytuje aktualny autoryzowany kompaktowy katalog i oblicza odciski pól. Gdy komplet ID i odcisków jest zgodny, zwraca jedynie potwierdzenie z liczbą pozycji. Przy różnicach zwraca aktualną listę ID, odciski nowych/zmienionych wierszy i te wiersze. Brak ID usuwa pozycję z nowego snapshotu; nowe ID jest dodawane. Niepełna/niespójna odpowiedź powoduje jedną próbę od zera; 401/403 nie udostępnia starej zawartości.
- To przyrostowa synchronizacja transferu, nie serwerowy dziennik zdarzeń: serwer nadal sprawdza aktualny katalog przy każdej synchronizacji. Odczyt wszystkich pozycji i obliczenie odcisków mogą nadal kosztować czas na NAS. Mapa odcisków w żądaniu także zużywa transfer; nie zakładamy oszczędności dla każdego rozmiaru katalogu.
- Diagnostyka: `browser.catalogSync`, `browser.watchIndex`, endpoint `mf:catalog/sync`.

## Testy i ograniczenia
- 622 testy Python, 134 skrypty Node. Testy nowego protokołu, awarii danych, 603 pozycji, zmiany/usunięcia/dodania, sesji, odmowy, limitów, wygaśnięcia i wspólnego indeksu. Pełny start 7 scenariuszy, biblioteki 1000–50000, oba popouty i obie karuzele na czterech ekranach.
- Nowa ścieżka Home i własnej biblioteki w Chromium z symulowanym API oraz asynchronicznym test double IndexedDB. Brak dostępu do nawigowalnego originu HTTP/file w środowisku testowym (ERR_BLOCKED_BY_ADMINISTRATOR), więc nie potwierdzono trwałości rzeczywistego IndexedDB. Brak SDK .NET 10; nie skompilowano C# i nie uruchomiono prawdziwego API Jellyfin. Nie zmierzono oszczędności na NAS ani podczas dostępu spoza LAN.
