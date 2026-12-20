# Gotowy katalog Home na dysku — 0.4.285.0

Jellyfin pozostaje jedynym autorytatywnym źródłem biblioteki i uprawnień. MisioFlix zapisuje jeden wspólny pochodny katalog (maks. 8 MiB), bez danych osobistych, oraz istniejący kompaktowy indeks NFO (szacunkowy limit 4 MiB). Nie utrzymuje całego snapshotu w RAM, nie używa SWAP ani mmap. Przy odczycie kompaktowym nie gromadzi dodatkowo pełnych wyników parsera NFO.

## NVMe
Zamontuj osobny zapisywalny katalog na SSD wewnątrz kontenera Jellyfin, np. `/cache/misioflix-nvme`, i ustaw:
```
MISIOFLIX_CATALOG_CACHE_DIR=/cache/misioflix-nvme
```
Katalog musi istnieć, mieć co najmniej 512 MiB wolnego miejsca i przejść próbę zapisu. W przeciwnym razie używany jest standardowy katalog danych Jellyfin. Wybrana lokalizacja nie zmienia się do restartu; poniżej 64 MiB zapisy są pomijane. Nie rozpoznajemy fizycznego typu dysku za montowaniem kontenera; każdy serwer musi mieć własny katalog. Nie migrujemy istniejących plików ani bazy Jellyfin.

## Zachowanie
- Po starcie serwera (15 s) następuje natywna weryfikacja biblioteki. Poprzedni snapshot pozwala pominąć powtórne przygotowanie wskazówek NFO dla zgodnych wierszy; aktualne członkostwo i klasyfikacja są nadal przeliczane. Nie uznajemy pliku za gotowy bez tego sprawdzenia.
- Zdarzenia ItemAdded/ItemUpdated/ItemRemoved scalają identyfikatory (maks. 2048). Zmiana serialu obejmuje jego sezony; zmiany pozycji są aktualizowane przyrostowo. Zdarzenie BoxSet/osób nie powoduje pełnej projekcji katalogu Movie/Series/Season. Nieznana zmiana strukturalnego folderu, zmiana konfiguracji, rewizji językowej, brak poprawnego pliku bazowego lub przepełnienie kolejki wymagają pełnej projekcji.
- Aktywne odtwarzanie, skan biblioteki i synchronizacja kolekcji NFO odraczają pracę. Podczas skanu i przez 5 minut od ostatniego zdarzenia bibliotecznego lub końca skanu (późniejszy sygnał) wspólny katalog nie jest gotowy dla HTTP ani do aktualizacji. Każde zdarzenie, także zduplikowane, przesuwa bufor. Nowe zdarzenie w trakcie przygotowania odrzuca jego publikację; zachowany plik pozostaje bazą dalszej aktualizacji. Autoryzowany odczyt Jellyfin nadal dostępny; prywatne snapshoty i indeksy statusów bez zmian. Nie jest to ogólny pomiar obciążenia NAS. Nieudana próba I/O ma rosnący odstęp 60–900 s; zwykłe odroczenie z powodu zmian nie jest błędem. Kontrola miejsca przed skanowaniem.
- Home nadal wykonuje Users/Me, Views i autoryzowane Items, a każdy ponownie użyty wiersz wymaga zgodności typu, widocznych bibliotek, klasyfikacji oraz rodzica sezonu. Anime zawsze sprawdza aktualny NFO; zapis Watchlist nie korzysta ze starych wskazówek MAL. Zmiana generacji w trakcie odczytu powoduje najwyżej jedno powtórzenie zwykłej ścieżki.
- Pełny reset diagnostyczny usuwa pochodne pliki i odracza rozgrzewkę o 2 minuty, aby nie fałszować wymuszonego zimnego pomiaru. Nie usuwa historii, preferencji ani danych Jellyfin.

## Testy na NAS
Porównuj 283 i 284 przy tej samej bibliotece, urządzeniu i sieci. W każdym scenariuszu wykonaj co najmniej 3 próby; podaj medianę i najgorszy czas od rozpoczęcia nawigacji do pierwszych widocznych karuzel.
1. Zrestartuj Jellyfin, poczekaj na log udanego przygotowania, wyczyść dane przeglądarki i otwórz Home. To zimny klient z gotowym katalogiem serwera.
2. Powtórz bez czyszczenia (ciepły start), potem odtwórz film i wróć na Home.
3. Osobno zmierz start natychmiast po restarcie, zanim rozgrzewka się zakończy.
4. Osobno wykonaj pełny reset diagnostyczny (celowo brak gotowego katalogu), po czym uruchom Home w ciągu 2 minut.
5. Podczas odtwarzania dodaj/zmień materiał; sprawdź log aktualizacji po zakończeniu odtwarzania. Sprawdź konto z ograniczonym dostępem i zmianę uprawnień.
6. Sprawdź obecność pliku w montowaniu NVMe i porównaj zużycie RAM, CPU, czasy katalogu oraz liczby trafień. Nie zapełniaj produkcyjnego dysku; test niskiej przestrzeni jest jednostkowy.

Diagnostyka: sharedHomeDiskRead, sharedHomePrepare, sharedHomeUpdate, sharedHomeReadyReads, sharedHomeUnavailableReads, sharedHomeRowsReused, sharedHomeRowsFallback, sharedHomeNfoChecks, sharedHomeRaceFallback, sharedHomePublished, sharedHomeDeferredOrFailed. CPU i RAM w raporcie dotyczą procesu Jellyfin w całej sesji, nie tylko rozgrzewki. Żaden wynik CI nie potwierdza limitu 2 s na rzeczywistym NAS.

## Korekta 285: aktywny katalog startowy

W 284 warunek !includeStartupPersonal wykluczał rzeczywisty zimny /catalog/startup i pełne /catalog/startup/refresh. Teraz oba korzystają ze wspólnej projekcji w ramach bieżącego autoryzowanego Items, a prywatny stan jest wyliczany wyłącznie z bieżącego JSON i historii użytkownika. Przy wyścigu zachowujemy żądanie danych osobistych również w odczycie awaryjnym. Gdy istniejący prywatny snapshot jest poprawny, pozostaje szybsza dotychczasowa ścieżka; nie ma powodu ponownie projektować wspólnych danych. Log podaje wybrany folder (administrator serwera). Raport diagnostyczny bez ścieżek rozróżnia startupProfileHits/Misses/Rows, sharedHomeAttempts, sharedHomeStartupAttempts, sharedHomeNotReady, sharedHomeMissingInvalidOrRevision, sharedHomeReadRaced oraz sharedHomePreferredStorage/DefaultStorage. Odczyt profilu ma osobną metrykę startupProfileRead. Brak trafień nie jest automatycznie awarią dysku, jeżeli trafiono w prywatny snapshot.

## 286 — zwykły start i powrót na Home

Prywatny snapshot i weryfikacja uprawnień zachowanych kart pobierają strony po maks. 800 zamiast 400. Nadal używają bieżącego uwierzytelnionego API, pełnej paginacji aż do pustej strony, sprawdzają typy i rodziców; brak zmian w zimnej pełnej projekcji. Weryfikacja NFO korzysta z jednego FileInfo na kandydata zamiast osobnego File.Exists i FileInfo. Zachowane długość, czas modyfikacji i utworzenia, kolejność kandydatów, ponowna kontrola po parsowaniu, brak ujemnego cache. Liczniki sharedNfoCandidates/CompactHits/ParsedHits/XmlReads/Missing i sharedHomeNfo pozwalają odróżnić koszt metadanych od XML. startupAccessQuery i startupProfileQuery mierzą czas aktualnego API, startupAccessPages/ProfilePages liczbę wywołań (łącznie z pustą stroną). Zmiana wielkości strony jest hipotezą wydajnościową; sprawdzić czas i RAM na NAS, nie zakładać przyspieszenia na podstawie CI.

### 286 — priorytet widocznych karuzel

Opcjonalny refresh i rozgrzewka statusów mają wspólną bramkę: oczekują na widoczne karty, kolejkę, przewijanie, odtwarzanie, wyszukiwanie, aktualizację preferencji i istniejące adaptacyjne wstrzymanie. Refresh nie wymusza rozpoczęcia po 6 s; po 30 s ciągłej blokady rezygnuje z tej próby (kolejny montaż lub jawne wywołanie może ponowić). Rozgrzewka statusów scala timery i nie rozpoczyna się podczas refreshu. Początkowa praca opcjonalna czeka również na resume i Watchlist. Jawne filtrowanie i bieżąca kontrola dostępu nie są opóźniane tą bramką. Nawigacja przerywa porzuconą kontrolę dostępu. Diagnostyka adaptiveStats: startupSyncDeferred/startupSyncSkipped. Brak obietnicy, że już rozpoczęty odczyt będzie przerwany przez przewijanie; nie zmieniamy autoryzacji.

## 287 — techniczny pierwszy odczyt

Nowy GET `/catalog/startup?technicalOnly=true` jest używany przy braku zachowanego klientowego katalogu. Tylko trafienie w prywatny zapis o aktualnych widokach i rewizji językowej omija UserData oraz podsumowania historii; pozostawia pełne bieżące autoryzowane Items, typy, rodziców i widoczne biblioteki. Zwraca `personal=null` (nie stary ani domyślny status). Zwykłe karty, filtry statusów, Watchlist i MAL nadal korzystają z właściwych aktualnych ścieżek. Brak prywatnego zapisu i walidacja/delta zachowują pełną ścieżkę. Dotychczasowy opcjonalny refresh po widocznych kartach nadal może przygotować pełny stan osobisty; przejście z nieznanego stanu do znanego unieważnia odpowiednie karty. Nie przechowujemy decyzji o uprawnieniach ani nie omijamy Jellyfin API. Diagnostyka: startupProfileTechnicalReads/PersonalReads i adaptive startupRestoreAttempts/Accepted/NoBaseline/Denied/RevisionMismatch/MalMismatch/RegistryMismatch/RetainedSaved/RetainedOversize/TechnicalPackets. Sprawdzić realny czas i obciążenie; pełna agregacja może nadal wystąpić w tle. Nie wdrożono natywnego zamiennika /Items bez weryfikacji zgodności semantyki 12.4.

## 288 — indeks statusów tylko na żądanie

Usunięto scheduleWatchWarmup i jej timery. Globalny indeks statusów nie jest pobierany spekulacyjnie przy montażu Home, zmianie danych MAL ani edycji statusu przy nieaktywnym filtrze. Istniejące odczyty na żądanie, TTL, współdzielenie, częściowe aktualizacje i unieważnianie pozostają. Widoczne karty nadal mają własne autoryzowane statusy. Pierwsze jawne użycie filtra może oczekiwać na odczyt, jeśli indeks nie jest dostępny. W raporcie 286 odczyt recommendationWatchStatus trwał 1687,76 ms, ale nie można przypisać go jednoznacznie do spekulacji, bo sesja obejmowała również filtry. Nie zakładamy oszczędności 1,69 s na krytycznej ścieżce startu; testować liczbę odczytów i CPU w identycznych sesjach bez filtrowania.

## 289 — przywrócenie automatycznej rozgrzewki (korekta 288)

Wymaganie płynności pierwszego przełączenia filtrów statusu w propozycjach i bibliotekach ma pierwszeństwo przed redukcją spekulacyjnych odczytów. Przywrócono dokładną implementację home.js i odpowiadające testy z 287. Rozgrzewka jest odraczana do ukończenia pracy widocznych karuzel, unika konkurencji z odświeżaniem katalogu, nie pobiera ponownie aktualnego indeksu i korzysta z istniejących częściowych aktualizacji. Nie zmieniono TTL ani zasad dostępu. Sekcja 288 opisuje wycofane zachowanie historyczne, nie aktualne działanie.

## 290 — odrzucanie zbędnej pracy

Unieważnienie całego indeksu lub częściowe oznaczenie zmienionych korzeni anuluje wszystkie już nieaktualne żądania indeksu. Kontrola generacji nadal odrzuca spóźnione odpowiedzi; nie zmienia się TTL ani zaplanowana rozgrzewka. watchIndex.aborted liczy sygnały anulowania, nie potwierdzone oszczędności CPU serwera. Przy recheckCatalog=false istniejący endpoint refresh nie konsumuje known: klient wysyła pusty obiekt zamiast tysięcy hashy. Przy true bez zmian. Diagnostyka sieci rozdziela catalog/startup, catalog/startup/validate, catalog/startup/refresh, catalog/access, home/watchlist/ready, home/startup-mal i home/startup-mal/refresh bez zapisywania URL z parametrami. Raport 289 wykazał 7,26 s dla zbiorczej grupy catalog, lecz nie identyfikuje trasy. Nie usunięto żadnej rozgrzewki, nie zmieniono importu MAL, nie dodano indeksów.

## 291 — mniejszy koszt pracy klienta

Raport 289 wykazał 73,7 ms wymuszonych układów w skryptach Home w całej sesji, niekoniecznie w zapisie pozycji. Odczyt pozycji przechodzi teraz raz po widocznych karuzelach i pobiera pojedynczy prostokąt dla każdej, zachowując kotwicę i wysokości. Równe referencje techniczne po mergeStartupCatalog nie są ponownie serializowane w changedStartupRecords; różne referencje nadal są porównywane jak wcześniej. Równe referencje osobiste również nie są serializowane. Ready Watchlist korzysta z istniejącego AbortController katalogu. Bez zmian czasu życia indeksów, danych lub funkcjonalności. Zysk czasu na NAS i w przeglądarce wymaga pomiaru; nie przypisujemy 7,26 s z raportu 289 tej poprawce.

## 292 — redukcja alokacji bez zmiany aktualności

StartupCatalogStore.Versions używa lokalnego ArrayBufferWriter i Utf8JsonWriter oraz 32-bajtowego skrótu na stosie dla całej partii. Kod C# sprawdza identyczność z dotychczasowym JSON/SHA256, także dla Unicode, dużych wierszy, null, zmian osobistych i analogicznego DTO MAL; mierzy alokacje dla 2000 wierszy. Walidacja pliku nadal sprawdza schemat, zakres, typy, identyfikatory, unikalność znormalizowanych GUID i tablice. AttachStartupHistory modyfikuje wyłącznie nową tablicę należącą do żądania. Nie pomijamy zapisów identycznych wierszy, ponieważ Started chroni przed starszym zapisem w toku. Nie zmieniono zasad autoryzacji, rozgrzewki, TTL, NFO ani kodu przeglądarki. Wynik alokacji testu nie jest pomiarem CPU/RAM całego NAS.

## 0.4.313 — konsolidacja zmian bibliotecznych

Po zakończeniu skanu i pięciu minutach ciszy aktualizacja przyrostowa odczytuje wyłącznie oczekujące identyfikatory i sezony zmienionych seriali, usuwa brakujące wiersze i zachowuje pozostałe. Jeśli wynik jest identyczny, nie zapisuje JSON ponownie; jeśli się zmienił, zapisuje atomowo jeden kompletny plik (nie modyfikuje fragmentu pliku w miejscu). Ostateczna podmiana pliku jest chroniona rewizją kolejki zdarzeń. W logach `accepted=True` oznacza gotowy wynik, również bez fizycznego zapisu. Sprawdzić: brak pracy podczas skanu i bufora, po buforze jeden wpis `shared Home update` dla zmian przyrostowych, poprawne dodawanie/usuwanie i brak regresji uprawnień. Zmiany strukturalne nadal wymagają pełnej projekcji w celu zachowania zgodności członkostwa.
