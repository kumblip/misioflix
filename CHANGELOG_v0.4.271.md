# MisioFlix 0.4.271.0 — United Database (wersja do dalszej weryfikacji)

## Instalacja i ochrona danych

Paczka źródłowa kumulacyjna względem 0.4.268.0: zawiera również 269 i 270. Nałóż ją na kopię repozytorium, nie na działający serwer. Nie wdrażaj produkcyjnie przed kompilacją .NET 10 i testem na Jellyfin 12.4. Nie trzeba instalować 269 ani 270. Nie usuwaj żadnych starych magazynów. Pierwsze przygotowanie przez administratora zachowuje źródłową kopię migracyjną z 270. Nowa baza: `united-database-v1/misioflix-united.db` w danych wtyczki. Stare katalogi serwera i stare IndexedDB nie są migrowane w miejscu, usuwane ani używane jako dowód uprawnień. Kolejne wydanie tworzy spójną kopię SQLite przez BackupDatabase, sprawdza quick_check, zapisuje ją pod `united-database-v1/backups/<stara>-to-<nowa>.db` i kontynuuje na istniejącym pliku. Zmiana numeru wersji nie usuwa tabel ani danych.

## Model

- `shared_items`, `shared_libraries`, `shared_relations`: metadane wspólne i powiązania deduplikowane między profilami w granicach serwera. Hash wspólnych rekordów umożliwia przejściowe zachowanie różnych wariantów lub rewizji, gdy profile nie mają identycznego widoku. Usuwanie wyłącznie rekordów bez referencji.
- `profiles`, `profile_items`, `profile_libraries`, `profile_relations`, `profile_mal_entries`: rewizje, dane prywatne, indywidualne uprawnienia, relacje dostępne dla profilu, stan oglądania, oceny, watchlista i pojedyncze wpisy MAL. Liczniki zależne od widoczności pozostają prywatne. Nie zapisujemy tokenów ani ścieżek do plików mediów w projekcji. Odczyt serwerowy odtwarza tylko autoryzowany zakres profilu i weryfikuje manifest oraz hashe. Baza na dysku nie jest dowodem uprawnień.
- Transakcja SQLite obejmuje całą zmianę rewizji. Różnice względem potwierdzonej poprzedniej rewizji aktualizują tylko zmienione rekordy; niezmienione wspólne rekordy i powiązania nie są przepisywane. W razie braku zgodnej bazy różnicowej odbudowa dotyczy tylko danego profilu. Limit SQLite 512 MiB dotyczy pliku głównego, nie kopii zapasowych ani chwilowego dziennika transakcji. Nie usuwamy profili automatycznie po przekroczeniu limitu; przygotowanie raportuje brak trwałego zapisu.
- IndexedDB: nowa fizyczna baza `mf-united-database-v1`, magazyny `shared`, `rows`, `snapshots`, `meta`, `malEntries`. Wspólne informacje kart, metadanych i faktów mają dokładne referencje z rekordów profili; części prywatne oraz wpisy MAL pozostają oddzielne. Odtwarzanie zachowuje dokładne bajty JSON, łącznie z kolejnością, ucieczkami znaków i formatem liczb. Przed wyświetleniem danych obowiązuje autoryzowana weryfikacja rewizji. Transakcyjny zapis, kontrola referencji przez indeks, ponowienie zapisu oraz odbudowa tylko zakresu profilu przy konflikcie. Reset nie otwiera starszych baz. Nadal maksymalnie 4 profile na urządzeniu, z budżetem pamięci/dysku jak wcześniej.
- Ustawienia: Przygotuj bazę / Odśwież bazę. Pierwsza operacja tworzy/poprawia dane wszystkich profili i pobiera powiązane konta MAL, druga jest jawnym ręcznym sprawdzeniem źródeł. Raport obejmuje liczbę wspólnych produkcji, bibliotek, relacji, prywatnych rekordów, wpisów MAL i rozmiar głównego pliku. Nie zwracamy administratorowi prywatnych danych innych profili. Automatyczny pełny odczyt MAL co 7 dni; ręczna zmiana wpisu pozostaje lokalną zmianą konkretnego wpisu i rodziny produkcji, bez ponownego pobrania całej listy z MAL. Zachowano reguły ramek, retencję 3 godzin i powiadomienia z 269/270.

## Korekta 271 — źródła, MAL i indeksy karuzel

- Aktywny SQLite zawiera `source_migrations` i `source_records`. Migracja źródeł historii, rund (w tym odcinków), watchlisty, statystyk, preferencji profili i archiwów MAL jest jednorazowa i transakcyjna per domena. Zachowano oryginalny format obiektów historii wewnątrz rekordów przypisanych do profilu i produkcji. Stare pliki są źródłem migracji, nie celem nowych zapisów. Brak klucza obcego do katalogu chroni historię po usunięciu produkcji lub projekcji. MAL: odrębna domena dla profilu i konta; zapis pojedynczego wpisu i nagłówka; dotychczasowe kopie dzienne/miesięczne pozostają.
- Kopia ZIP obejmuje spójny plik SQLite (online backup, quick_check). Przywracanie przed uruchomieniem usług; starszy format backupu bez SQLite jest odrzucany, jeżeli istnieje aktywna baza United. Nie synchronizuje nowych danych wstecz do starszej wersji. Należy zachować kopię przed migracją.
- Negocjowane `headerDelta`: przesyłanie zmienionych kluczy MAL (entries/versions) lub zmienionych pól nagłówka; kontrola manifestu po złożeniu. Pełny nagłówek pozostaje prawidłowym fallbackiem przy braku wspólnej rewizji lub kiedy mniejszy. 
- Karuzele: zapis ID w `snapshots.viewIndexes` w istniejącym IndexedDB. Klucz widoku i sygnatura ustawień, ograniczenie liczby i rozmiaru indeksów, odczyt wyłącznie po autoryzacji odpowiedniej rewizji. Widoki zależne wyłącznie od rekordu mogą przeliczać zmienione i usunięte ID; przy zmianie nagłówka, ustawień lub zależności następuje ponowne filtrowanie. Warunki czasowe, oczekujące i część filtrów statusu pozostają obliczane na bieżąco. SQLite: indeks powiązań dostępnych dla profilu `carousel_members`; nie implementuje wszystkich reguł własnych karuzel po stronie serwera. 

## Korekta: urządzenia, współdzielone odczyty i wycofanie starych katalogów

- Aktywny wygląd jest przypisany do losowego 256-bitowego identyfikatora przeglądarki/originu, a nie do profilu. W SQLite `source_records` używa domeny `device-appearance` i SHA-256 identyfikatora. Przenośne szablony są przypisane do profilu (`portable-appearance`). Edycja lokalnej kopii nie zmienia opublikowanego szablonu. Pierwsze otwarcie może jednorazowo skopiować dawne ustawienia profilu. Widoki: telefon pion/poziom, tablet, desktop. Kopiowanie szablonu telefonu zachowuje oba widoki, nie nadpisuje desktopu. Wyczyszczenie localStorage, inny origin lub inna przeglądarka oznacza inne urządzenie; brak dostępnego magazynu nie powoduje wspólnego domyślnego identyfikatora.
- Przy `Przygotuj bazę` i `Odśwież bazę` kolejne profile współdzielą pulę zweryfikowanych pól Genres, Overview, DateCreated (32 MiB). Następny profil nadal otrzymuje własny autoryzowany wykaz ID, UserData, liczników i widoków; nowe ID można uzupełnić zapytaniem celowanym. Zmiana wspólnej rewizji, brak danych lub limit wymuszają normalny odczyt. Raport przygotowania zawiera fullPages, lightPages, targetedPages, reusedRows, uniqueRows. Nie jest to pojedyncze globalne pobranie wszystkich metadanych, a optymalizacja wspólnych pól podczas przygotowania. Pozostałe odczyty i przeliczenia per profil nadal istnieją.
- Pełne stare endpointy katalogowe (`catalog`, `catalog/sync`, `catalog/startup`, validate/refresh, `home/startup-mal/refresh`) odpowiadają 410. Usunięto serwerowe ścieżki tworzenia starych projekcji startup/ownIndex i wyłączono kompilowanie dwóch dawnych klas magazynów w pluginie. Pozostały w źródłach na potrzeby historycznych testów. Główne ścieżki klienta korzystają z United, nie otwierają dawnych baz IndexedDB, nie odświeżają ich ani nie zapisują. Usunięto odtwarzanie starych pełnych katalogów i okresowy warmup. Pozostały niektóre nieaktywne funkcje/adaptery i nazwy kompatybilności; nie przeprowadzono pełnego fizycznego usunięcia każdego symbolu. Odczyty szczegółowe, autoryzacyjne, lokalny MAL i obsługa niestandardowych bibliotek pozostają.
- Dostosowano testy, które wymagały wycofanych endpointów, do kontraktu United/410 i braku starych odczytów. Wcześniejsze wersje testów są zachowane w poprzednich paczkach. Testy niezależnych funkcji i protokołu United nadal są uruchamiane.

## Ograniczenia

- Ustawienia są rozpoznawane per przeglądarka i origin, nie sprzętowy identyfikator telefonu/komputera. Rzeczywista migracja wyglądu i działanie endpointu C# nie zostały uruchomione na Jellyfin. Natywne dane Jellyfin, dane uwierzytelniające MAL, konfiguracja pluginu i część pomocniczych magazynów pozostają osobne.
- Własne karuzele nadal mają przede wszystkim trwałe indeksy klienta, a nie kompletny materializowany indeks wszystkich karuzel serwerowych. Nie gwarantujemy aktualizacji wszystkich indeksów, gdy urządzenie jest offline.
- Limit SQLite 512 MiB dotyczy także danych źródłowych; potrzebny pomiar rozmiaru historii. Nie potwierdzono limitu całkowitego RAM 200 MiB.

## Weryfikacja tej paczki

- 727 testów Python, 152 skrypty Node.js: PASS. Nowe testy: separacja rekordów SQLite (produkcyjny DDL), stabilność i izolacja identyfikatora urządzenia, kopiowanie szablonów, statyczne sprawdzenie uprawnień i puli wspólnej. Testy C# nie były wykonywane. Testy IndexedDB w Node korzystają z symulacji transakcji.
- `node --check` dla wszystkich Web/*.js: PASS.
- Chromium, `tools/test_united_269_checked_browser.py`: PASS (160 rekordów, nawigacja, jeden odczyt United, zero dawnych odczytów katalogowych, ręczna weryfikacja, MAL i zdarzenia współdzielone). Symulowany backend, nie działający Jellyfin.
- Chromium, `tools/test_united_269_record_disk_browser.py`: zablokowany przed testem przez ERR_BLOCKED_BY_ADMINISTRATOR. Nie jest to zaliczenie testu rzeczywistego IndexedDB.
- Brak SDK .NET 10: nie skompilowano C# i nie potwierdzono integracji SQLite ani migracji na rzeczywistym Jellyfin. Nie wdrażać produkcyjnie.

## Korekta wdrożeniowa (zastępuje wcześniejszą paczkę 271)

- Usunięto twardy limit pliku SQLite 512 MiB; próg jest ostrzeżeniem, nie kwotą dla danych źródłowych. Przy dalszym wzroście należy monitorować wolne miejsce. Limity odtwarzalnego cache pozostają osobne.
- Kopie i przywracanie: kontrola schematu, quick_check, foreign_key_check, znaczników migracji; SQLite online backup zamiast podmiany aktywnego pliku; inicjalizacja tabel źródłowych razem ze schematem. Przygotowanie bazy przechowuje znacznik MAL w SQLite i izoluje błędy poszczególnych profili. Przywracanie nadal wymaga weryfikacji na rzeczywistym serwerze.
- Zdarzenia NFO zwiększają rewizję źródła, nie tylko licznik powiadomień. W razie nieobsługiwanego lekkiego zapytania Jellyfin następuje autoryzowany pełny odczyt United, nie powrót do starego katalogu.
- IndexedDB: zamykanie spóźnionego połączenia po zablokowanym otwarciu, ochrona kolejnej próby przed nadpisaniem stanu przez stare zdarzenie.
- W tej wcześniejszej korekcie dodano dodatkowe testy CI; zostały one wycofane w korekcie opisanej poniżej. Wynik tych etapów nie został potwierdzony lokalnie. Brak SDK .NET 10; realny IndexedDB w tym środowisku zatrzymuje blokada nawigacji Chromium. Testy z symulowanym API oraz retencja przeszły.
- Nadal nieukończone: jeden globalny odczyt metadanych wszystkich profili, fizyczne usunięcie wszystkich nieaktywnych adapterów starego katalogu, pełna materializacja własnych karuzel w SQLite. Nie potwierdzono limitu całkowitej pamięci 200 MiB ani migracji na NAS. Ta paczka nie stanowi gwarancji bezbłędnego wdrożenia.


## Etap 1 — karuzele i czas NAS

Zob. `ETAP_1_KARUZELE_271.md` — zakres wdrożenia, testy i ograniczenia. Etap nie jest jeszcze zamknięty.


## Etap 1 — dodatkowe zabezpieczenia indeksów

Osobna tabela indeksów profilowych, opcjonalny worker źródłowy z kontrolą rewizji i kluczem usługi, odrzucanie spóźnionych zapisów, pomijanie usuniętych kont, szybsze wykorzystanie gotowych członków przez klienta. Szczegóły i nieukończone elementy: `ETAP_1_KARUZELE_271.md`.

## Etap 1 — transport i walidacja indeksów

Oddzielono indeksy od nagłówka katalogu, dodano manifest SHA-256, delty indeksów, selektywny zapis IndexedDB i normalizację gatunków Unicode. Utrzymano limity bezpieczeństwa oraz stare dane. Etap 1 nadal nieukończony; zob. ETAP_1_KARUZELE_271.md.

## Przywrócenie standardowej publikacji

Przywrócono oryginalne workflow i runner testów z 268; usunięto dodatkową instalację przeglądarek i samodzielne skrypty testów przeglądarkowych, w tym wcześniejsze narzędzia opcjonalne. Zachowano testy funkcjonalne, poprawki próbek C# oraz kod produkcyjny bez zmian. Rzeczywista migracja i IndexedDB pozostają niepotwierdzone.

## Czyszczenie repozytorium i wycofanego kodu katalogowego

Usunięto dawne aktualizatory v100, eksperyment silnika kart, historyczne nieuruchamiane testy i instrukcje, ostatni osierocony skrypt przeglądarkowy oraz dwie klasy starych magazynów, wcześniej wyłączone z kompilacji. Usunięto nieaktywne bufory i funkcje starego katalogu w home.js, w tym job startowy bez aktywnego producenta danych, jego delty, timery i no-op IndexedDB. Zachowano właściwą retencję United, kolejność i przewijanie, odczyty autoryzowane dla niekompatybilnych zakresów, właściwe źródła danych i migratory. Diagnostyka odczytuje bieżące statystyki United zamiast wycofanych liczników. Testy odnoszą się do nowej architektury; testy wyłącznie usuniętych implementacji wycofano. Nie zmieniono workflow ani wersji. Nie potwierdzono kompilacji C# ani pracy na rzeczywistym Jellyfinie; pozostałe etapy United nie są ukończone.
