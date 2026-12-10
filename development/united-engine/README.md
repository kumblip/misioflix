# United — brama A, prototyp magazynu trwałego

**NIE WDRAŻAĆ. Nie wgrywać na main.** Baza kodu 0.4.279.0, bez nowego numeru wydania. Ten katalog to izolowany projekt .NET 10, nie część kompilacji pluginu. Nie otwiera rzeczywistej bazy NAS-a. Uruchomienie testów tworzy tymczasową SQLite i usuwa ją po zakończeniu. W docelowej integracji tabele mają trafić do tej samej `misioflix-united.db`, ale migracja produkcyjna i zgodność z backupem/rollbackiem to odrębna brama G.

## Uruchomienie

```
python test_engine_sql.py
dotnet run --project EngineTests.csproj --configuration Release
```

Pierwsze polecenie wykonuje dokładne instrukcje SQL pobrane z `EngineSql.cs` w Python sqlite3. Drugie uruchamia rzeczywisty kod C# z Microsoft.Data.Sqlite, jest obowiązkowe przed zamknięciem A. W środowisku przygotowania nie było dotnet ani csc; nie wykonywano drugiego polecenia. Nie jest to dowód kompilacji ani działania całej wtyczki. Stare testy `tools/run_tests.py`: 767 Python / 152 Node, bez zmian istniejących plików.

## Zakres

- 7 tabel (w tym wersja schematu modułu), klucze i indeksy, addytywna transakcja inicjalizacji; `PRAGMA user_version` legacy pozostaje 1; częściowy schemat jest błędem, nie jest automatycznie zerowany.
- `Scope(Server, Profile)` — prywatny zakres GUID, wspólny zakres z `Guid.Empty`. Sekwencja monotoniczna **w obrębie zakresu**, nie globalny zegar między serwerami. `serial` zmienia się przy zdarzeniu, luce i commit; `generation` wyłącznie przy zmianie treści (ustalanej przez przyszły producer). Kursor wskazuje zatwierdzone zdarzenia, `head` ostatnie zapisane. Dostęp nie jest przechowywany ani przyznawany przez te stany.
- `Register`, `Append`, `MarkGap`, `Capture`, `Commit`, `InvalidateProjection`. Deduplikacja po GUID zdarzenia w oknie retencji; konflikt znanego ID oznacza lukę. Brak globalnej semantyki exactly-once. Własne źródło może być zapisane callbackiem w transakcji zdarzenia; callback musi być idempotentny również po przepełnieniu lub wygaśnięciu deduplikacji. Nie wywołuje MAL/HTTP. Przy przepełnieniu zachowuje zmianę własnego źródła i zapisuje lukę zamiast zgubić źródło.
- Capture czyta spójny stan zakresu i wspólnego stanu, bez utrzymywania transakcji w czasie obliczeń. Commit używa SQLite BEGIN IMMEDIATE i ponownie porównuje oba stany. Zmiana równoległa powoduje Superseded, bez wywołania zapisu projekcji. Bez zmian nie ma nowej generacji. Transakcja obejmuje zapis projekcji (zaufany callback), fingerprinty, zależności, checkpointy, deltę, kursor i retencję. `synchronous=FULL` — bez zmniejszania trwałości.
- Nieprzygotowany zakres, luka lub niezgodność wspólnej generacji blokują zwykły batch; jawne uzgodnienie wymaga checkpointów 9 domen. Są to typy robocze, docelowa macierz domen i rzeczywista kompletność źródeł zostaną ustalone w B/C. Nie wystarczy wyliczyć hash z dowolnej wartości: producer musi udowodnić pokrycie. Shared jest osobną kolejką; zmiana jego generacji wymusza uzgodnienie prywatnych zakresów (konserwatywnie; jeszcze nie ma przyrostowego fan-out). Restart nie gwarantuje kompletności: adapter ma oznaczyć lukę przed wznowieniem (nie jest podłączony).
- Retencja: domyślnie 4096 oczekujących zdarzeń per zakres (konfigurowalna); 1024 ostatnie potwierdzone; 256 generacji delty, do 4096 ID w jednej delcie, większy wynik wymaga jawnego uzgodnienia z Reset. Nie usuwa niepotwierdzonych zdarzeń. Przy brakującym wpisie zwykły Capture zapisuje lukę i zwraca null. Brak globalnego limitu liczby profili i łącznych bajtów, brak mechanizmu backoff — do doprecyzowania przed integracją. Retencja nie jest jeszcze kontraktem klienta.
- `InvalidateProjection` unieważnia wyłącznie stan oraz indeksy nowego modułu, nie usuwa tabel historii ani starej projekcji. Kolejny commit wymaga Reset. Właściwe usunięcie materializowanych wierszy należy do producer/migracji. Brak drugiej bazy katalogowej lub tabel z duplikatami kart.

## Co nie zostało zweryfikowane

- C# nie skompilowano, nie wykonano testów rzeczywistych metod Store. Testy Python potwierdzają zachowanie SQLite, a nie poprawność wywołań C#. Testy C# są przygotowane, obejmują m.in. zdarzenia zduplikowane, współbieżność, retry, checkpointy, zapis własnego źródła, awarię po zapisie, reset bez usuwania historii i uszkodzony schemat.
- Testowy callback zapisu jest umyślnie ogólny; kontrakt wymaga zaufanego wywołującego (bez commit/rollback, bez efektów zewnętrznych). W C należy zastąpić go konkretnym writerem istniejących tabel i zweryfikować kompletność wejść, porównanie wyniku i brak zmian poza zakresem. Nie jest to zabezpieczenie przed złośliwym kodem wewnętrznym. Nie ma połączenia z produkcją, autoryzacją, eventami Jellyfin, SSE, czytnikiem ani UI.
- Wydajność: test 50 000 wpisów dziennika, pobranie jednego oczekującego wpisu używa indeksu PK i 44 instrukcji maszyny SQLite. To nie jest test 50 000 produkcji, pełnego katalogu, NAS-a ani pierwszego startu. Testy dużych katalogów pozostają w F.

**Archiwalny stan A: brama wymagała wykonania C#. Użytkownik potwierdził zielony wynik workflow A.2 na gałęzi testowej; patrz B.1 niżej.**

## A.2 – ciągłość po restarcie i kontrola checkpointów

- `MarkServerRestart(server)` ustawia lukę atomowo dla zakresu wspólnego i wszystkich zarejestrowanych profili jednego serwera, zachowując generację, kursor, dane i historię. Zmienia serial, więc batch sprzed restartu nie może zostać zatwierdzony. Nowy zakres i tak startuje z luką. Przyszły host musi wykonać tę operację **przed** udostępnieniem odczytów i uruchomieniem workera. Jeśli operacja się nie powiedzie, nie uruchamiać nowego silnika. To nie jest jeszcze adapter zdarzeń ani procedura włączona w pluginie.
- `CheckpointCoverage` sprawdza dziewięć wpisów domenowych: kompletność, zakres sekwencji względem zatwierdzonego kursora i format skrótu. Capture wykrywa brak także przy pustej kolejce; Commit kontroluje ponownie przed callbackiem zapisu. Brak lub nieprawidłowy checkpoint blokuje zwykłą aktualizację i wymusza uzgodnienie; prywatne uzgodnienie jest blokowane, gdy niespójny jest zakres wspólny. To kontrola strukturalna, nie dowód prawdziwości skrótu ani kompletności rzeczywistych zdarzeń Jellyfin.
- Zapis luki po zakończeniu transakcji odczytu jest warunkowy względem zaobserwowanego serialu (`GapIfSerial`), żeby nie unieważnić nowszego, prawidłowo uzgodnionego stanu. W przypadku równoległego zapisu następny odczyt ponownie sprawdza aktualny stan.
- Dodatkowe testy SQL: atomowość restartu i izolacja serwera, brak/nieprawidłowy checkpoint, wyścig zapisu luki oraz rzeczywiste zakończenie osobnego procesu (`os._exit`) w otwartej transakcji. Wszystkie 14 testów SQLite zaliczone; 767 Python / 152 Node regresji zaliczone. Nowe scenariusze C# przygotowane, nadal nie wykonane.
- Bez zmiany schematu, wersji pluginu, kodu produkcyjnego i workflow. **A.2 nadal nie jest instalacyjnym FIX-em.**

### Odbiór C# (bez instalacji)

W katalogu pełnych źródeł, na komputerze z SDK .NET 10 i dostępem do NuGet, wykonaj:

```
python3 development/united-engine/test_engine_sql.py
dotnet run --project development/united-engine/EngineTests.csproj --configuration Release
```

Wynik drugiego polecenia musi zakończyć się `All C# engine tests passed.` i kodem wyjścia 0. Nie tworzy DLL pluginu ani wydania. Można uruchomić te same polecenia na osobnej gałęzi testowej GitHub Actions. Nie uruchamiać workflow publikacji; nie scalać gałęzi do main. Brak SDK i DNS NuGet w środowisku roboczym jest rzeczywistą blokadą odbioru A. Nie uznawać testów SQL za test C#.


## B.1 – trwały adapter przyjmowania zdarzeń Jellyfin (moduł roboczy)

**A.2:** użytkownik potwierdził wykonanie workflow bez problemów. Nie otrzymano pełnego logu; odbiór A.2 opiera się na tej informacji. B.1 wymaga ponownego wykonania całej bramy A po zmianach oraz nowych testów.

- `EventIngress` przyjmuje sygnał po starcie, synchronicznie zapisuje w rejestrze, nie uruchamia projekcji i nie używa tokenu. Każde powiadomienie bez trwałego ID dostaje nowe GUID; nie deduplikuje po samym root. Do testów/źródeł z wiarygodnym ID istnieje jawny parametr `stableEventId`.
- Dziennik przechowuje rzeczywiste ID źródłowe i wskazówkę root. Dla Movie/Series root=ID; dla Season/Episode root=SeriesId. Wszystkie sygnały to `Invalidate`, nie polecenie skasowania rodziny. Przyszły producer musi odczytać bieżący stan i dawną zależność po source_id (np. przeniesienie odcinka do innej rodziny). Nie można jeszcze uznać zakresu za kompletny.
- Zdarzenia `UserDataSaved` trafiają wyłącznie do profilu z args.UserId. Brak identyfikatora profilu oznacza lukę serwera, nie zapis danych prywatnych w shared. Brak root przy znanym profilu oznacza lukę tylko tego profilu. Zdarzenia biblioteki trafiają do shared, nierozpoznawalny typ/rodzic do luki serwera. Zdarzenia kolekcji i użytkownika na razie konserwatywnie oznaczają lukę całego serwera (nie mamy zweryfikowanego mapowania ich zakresu). To nie jest optymalizacja tych zdarzeń.
- `JellyfinAdapter` ma typowane subskrypcje siedmiu zdarzeń bibliotek/kolekcji/użytkownika oraz `UserDataSaved` (3+3+1+1). Kod w oddzielnym projekcie `development/united-jellyfin-adapter/AdapterCompile.csproj` odwołuje się do tych samych pakietów 12.4.0 co produkcja. Brak rejestracji DI/hosted service w pluginie. Start dopina zdarzenia przed barierą restartu; zdarzenia przed aktywacją nie są potwierdzone i muszą być objęte uzgodnieniem. Po zatrzymaniu zapisuje barierę restartu i odłącza subskrypcje. Wymaga jednego właściciela na serwer. Nie używać jako dowodu dostępu.
- Nieznana luka wspólna lub przepełnienie/konflikt wspólnej kolejki atomowo oznacza lukę wszystkich znanych zakresów tego serwera (nie zmienia innych serwerów, nawet gdy późniejsze uzgodnienie shared jest no-op). Błąd zapisu przełącza ingress do trwałego w obrębie procesu stanu Faulted i próbuje zapisać lukę. Jeśli SQLite jest niedostępne, sam brak trwałego markera nie oznacza poprawności. Przyszły host musi blokować publikację i processing, a po restarcie wymagać uzgodnienia. Nie ma jeszcze zintegrowanej bramki publikacji; sam `Status` nie zapewnia atomowej autoryzacji.
- Schemat **wyłącznie prototypu** z 1 na 2: dodatkowa kolumna `source_id` w `united_change_log`, kontrola deduplikacji obejmuje również source_id. Stare tymczasowe bazy A.2 nie są automatycznie migrowane. Testy tworzą świeże bazy, nigdy nie otwierają bazy NAS. `PRAGMA user_version=1` legacy i oryginalny schema pluginu pozostają nietknięte. Migracja produkcyjna nadal odrębna brama G.
- Wąskie gardło: zapis każdego powiadomienia z `synchronous=FULL` i blokadą serializującą może kosztować dużo przy częstym progress. Nie obniżać trwałości i nie gubić zdarzeń; zmierzyć na hoście przed integracją. Brak gwarancji kompletności zdarzeń Jellyfin między transakcją źródła i callbackiem. Brak rejestracji zdarzeń NFO, plików, własnych źródeł, MAL, preferencji i czasu; adaptery odczytu bez tokena oraz rzeczywista autoryzacja nadal niezaimplementowane. Nie uruchamiać producer ani czytnika z tego prototypu.

### Odbiór B.1

```
python3 development/united-engine/test_engine_sql.py
dotnet run --project development/united-engine/EngineTests.csproj --configuration Release
dotnet build development/united-jellyfin-adapter/AdapterCompile.csproj --configuration Release
```

Lokalnie 15 testów SQL, bez SDK .NET 10. C# przygotowany: ponowny A.2, nowe przypadki tożsamości źródła, wielu profili, konfliktu, równoległości, overflow, braku rodzica, restartu, błędu zapisu i błędu zapisu samej luki. Oczekiwane `All C# ingress tests passed.` i `All C# engine tests passed.`, a następnie udany build AdapterCompile. Kompilacja w CI nie zastąpi testu wywołań przez prawdziwy host Jellyfin. B.1 nie zamyka bramy B; nie rozpoczynać C.

## B.2 – atomiczne źródła własne (prototyp)

- B.1: GitHub Actions run 48604212845, commit daa52fab23feb46d93682b0592ed92e73fde70eb: sukces SQL, C# i kompilacji Jellyfin 12.4. Test hosta pozostaje otwarty.
- B.2 obejmuje tylko istniejące rekordy watch-history, watchlist i home-preferences. Bez nowych tabel ani kopii źródeł. Schemat prototypu pozostaje 2.
- WriteOwned używa jednej transakcji SQLite dla istniejącego source_records, dziennika i kursora head lub jawnej luki. Nie wolno wywołać go po starym WriteSource: docelowo zastępuje transakcję starego writera. Brak migracji, nieprawidłowy JSON i awaria zapisu blokują mutację. Wynik Offline/Faulted nie oznacza zapisanego źródła; Gap oznacza źródło zapisane z barierą. Przy niezmienionym JSON brak nowego zdarzenia.
- Historia ma dokładny klucz root. Watchlista przechowuje pełny stan profilu; wyłącznie zaufany caller, po udowodnieniu kompletności zależności, może przekazać completeRoots. Sam adapter nie dowodzi kompletności różnicy JSON. Brak kompletnej listy, pusty/nieprawidłowy root lub przekroczenie limitu oznacza lukę profilu. Przy overflow zapis źródła i luki jest atomowy, nie powstaje częściowy batch. Preferencje na razie konserwatywnie oznaczają lukę profilu, bez udawania ID produkcji.
- Dotyczy wyłącznie nowych zapisów przez jeden właścicielski writer po migracji. Brak hooków do produkcji, integracji z pamięcią RAM, rzeczywistej autoryzacji i odczytów źródeł. B.3 pozostają zewnętrzne źródła (NFO, MAL, granice czasu i konfiguracja), ich kompletność i mapowanie zależności; nie przechodzić jeszcze do producenta.
- Testy C# tworzą syntetyczne source_records i source_migrations w osobnej bazie, sprawdzają brak zdarzeń dla identycznego JSON, izolację profili, wiele rootów, overflow, nieznany zakres, awarię journal INSERT, brak migracji, nieprawidłowy JSON i stan Offline.

## B.3.1 – atomowy zapis pojedynczej pozycji lokalnego archiwum MAL

- B.2: GitHub Actions run 48605601203, sukces SQL, C# i kompilacji adaptera. B.3.1 nie jest jeszcze pełną obsługą MAL.
- Zachowano format istniejącego source_records: domena mal-archive:<profil>:<konto>, klucz liczbowy MAL ID, osobny rekord meta. Entry i meta zapisują się atomowo z dziennikiem lub prywatną luką. Brak dodatkowego archiwum. Wszystkie inne wpisy, konta i profile pozostają nietknięte.
- Wymagany obserwowany Revision istniejącego meta; nieaktualna rewizja/brak meta zwraca Superseded bez zapisu. Częściowy zapis nie zmienia Complete, BaseAsOf ani FullReadStarted i nie cofa AsOf; nowe dane wymagają nowej rewizji. WAL/SQLite transakcja nie zapewnia jednak zgodności ze zdalnym MAL; istniejący mechanizm odczytu i ponawiania musi pozostać zachowany. Nie wysyłamy żadnej operacji HTTP ani nie przechowujemy tokenów.
- MalSourceKey koduje odwracalnie konto i ID wpisu w source_id wyłącznie w Domain.Mal. Profil wynika ze scope. Rooty to komplet starego i nowego mapowania, który musi udowodnić przyszły caller; brak mapowania oznacza lukę. Inny profil, inna tożsamość konta, nowa kompletność i zmiana autorytatywnej obserwacji nie mogą być potraktowane jako zwykła edycja wpisu. Zmiana username wymaga uzgodnienia profilu. Brak jeszcze integracji z istniejącymi AccountLinkGate, ListLocks, LocalArchiveGate i pamięcią LocalArchives; nie używać w produkcji.
- B.3.2: pełny import/odświeżenie listy, w tym brak kompletnej listy oraz powiązanie/odłączenie konta. NFO, konfiguracja, granice czasu i weryfikacja rzeczywistych odczytów źródeł nadal otwarte. Zachować interwał 7 dni oraz wyłącznie jawne zdalne edycje MAL.

## B.3.2 – pełny import MAL (lokalny prototyp)
- B.3.1: GitHub Actions 48606336244, sukces. Full refresh przyjmuje wyłącznie kompletną, zweryfikowaną przez caller listę. Zachować FileGate, weryfikację powiązanego konta, istniejące GET, 7-dniowy harmonogram, historię kopii oraz obsługę błędów. Brak HTTP i tokenów w prototypie.
- WriteMalFull porównuje oczekiwaną rewizję (lub jawne "absent"), odrzuca starszą obserwację, porównuje JSON semantycznie i zapisuje wyłącznie zmienione/dodane/usunięte rekordy jednego archiwum. Nie zmienia rewizji ani pełnej obserwacji przy identycznej liście; harmonogram pozostaje odpowiedzialnością istniejącego kodu. Pełny pusty wynik jest dopuszczalny tylko po potwierdzonym kompletnym pobraniu. Niekompletne wejście nie zastępuje danych.
- Każde zmienione ID MAL ma komplet zależności dawnych i nowych poświadczony przez caller, także przy usunięciu. Brak mapowania, zmiana nagłówka lub przepełnienie kolejki oznaczają prywatną lukę, zapisaną atomowo z archiwum. W przeciwnym razie konkretne sygnały zapisują się w tej samej transakcji. Nie kasuje produkcji Jellyfin. Brak dodatkowej kopii archiwum.
- MalAccountChanged to jawna prywatna bariera po zmianie powiązania, bez usuwania archiwów. Integracja z istniejącą blokadą konta, plikiem OAuth, cache RAM, harmonogramem i rzeczywistymi odczytami pozostaje otwarta. Token file i SQLite nie są wspólną transakcją; host musi blokować publikację przy błędzie i uzgadniać tożsamość po restarcie.
- Testy syntetyczne: pierwsza pełna lista, no-op, semantycznie równy JSON, zmienione/dodane/usunięte ID, stare rewizje, overflow, brak mapowania, rollback usunięcia, rozdzielenie kont/profili, pusta kompletna lista, odmowa niekompletnej. B.4 NFO/konfiguracja/czas pozostaje odrębna.

## B.4.1 – adapter powiadomień NFO
- B.3.2: GitHub Actions 48607008362, sukces. Prototyp NfoNotifications przyjmuje kompletny, zaufany resolver dawnego i bieżącego mapowania ścieżki na ItemAddress. Nie zapisuje ścieżek ani treści NFO; source_id jest ID Jellyfin, nie ID pliku. Zmiana nazwy uwzględnia oba adresy, duplikaty w jednym powiadomieniu są usuwane, osobne zdarzenia nie są deduplikowane po root.
- Wspólny batch jest atomowy: zapis wszystkich sygnałów Metadata/Invalidate lub luka całego serwera przy nieznanym zakresie i overflow. Brak kompletnego mapowania, niedostępny katalog lub błąd watchera nie są dowodem świeżości. Nie ma jeszcze produkcyjnego resolvera, indeksu ścieżek, rejestracji DI, ani uzgadniania zmian niewidocznych dla watchera. Nie używać jako autoryzacji.
- NfoWatchAdapter tworzy rzeczywisty FileSystemWatcher dla jawnych katalogów, obejmuje podkatalogi, rename oraz błędy. Konserwatywnie oznacza także lukę przy nie-NFO create/delete/rename (możliwa zmiana katalogu); to może generować nadmiar uzgodnień przy skanowaniu mediów. Przed produkcją konieczny pomiar oraz dokładny indeks katalogów; nie obniżać bezpieczeństwa dla wydajności. Nie zapisuje do mediów. Start/stop i zmiana zestawu watcherów wymagają uzgodnienia.
- Testy sprawdzają logikę powiadomień, atomowość overflow, izolację serwera, nieznane mapowania, rzeczywiste utworzenie i zwolnienie watchera oraz brak katalogu. Nie gwarantują kompletności callbacków na NAS. B.4.2 konfiguracja i granice czasowe pozostają otwarte.

## B.4.2 – konfiguracja, indeks języka i granice czasowe
- B.4.1: GitHub Actions 48608284046, sukces. ConfigurationObservation porównuje w RAM wyłącznie SHA-256 projekcji pól katalogowych. JellyfinConfigurationAdapter kompiluje się z istniejącym PluginConfiguration i jawną listą pól, bez MalClientId/MalClientSecret/MalRedirectUri. Pierwsza obserwacja i zmiana wymagają uzgodnienia shared+profili; identyczna konfiguracja nie zapisuje zdarzeń. Nie zapisuje konfiguracji do bazy. Host musi w przyszłości obserwować właściwe mutacje, sprawdzać źródło przed publikacją i odbudować zestaw watcherów z barierą. Konfiguracja zmieniona podczas niedostępności jest objęta uzgodnieniem po starcie.
- LanguageIndexChanged konserwatywnie oznacza lukę serwera, dopóki rzeczywisty indeks nie udowodni kompletnego mapowania. Nie zmienia harmonogramu ani danych indeksu językowego.
- CarouselDue przyjmuje dokładne istniejące carouselNextCheck (UTC unix milliseconds) i State z TEJ SAMEJ transakcji odczytu zatwierdzonego nagłówka. Nie zmienia reguł CNextBoundary, CDays, strefy Europe/Warsaw ani dat MAL. Zdarzenie tylko dla aktualnego, czystego profilu i czystego shared, z kompletnymi checkpointami; wcześniejszy deadline, wyścig lub oczekujące zmiany źródłowe nie mogą spowodować dodatkowej aktualizacji. Jeden CAS State atomowo zapisuje zdarzenie Domain.Carousel/Invalidate z zarezerwowanym w tej domenie adresem widoku (NIE ID produkcji). Producer musi specjalnie obsłużyć ten adres i przeliczyć widok oraz następny deadline, nawet gdy membership nie ulegnie zmianie. Nie ma jeszcze czytnika deadline ani produkcyjnego schedulera.
- Obserwacja cofnięcia UTC wymusza uzgodnienie serwera, ponieważ wcześniejszy przedział może znów być aktywny. Nie zakłada kompletności sygnałów czasowych przy restarcie i nie udziela dostępu. Przy błędzie SQL pozostaje bariera Faulted.
- Testy obejmują zmianę/identyczną konfigurację, zakres shared, granicę czasową, izolację profili, replay, stale CAS, wyścig ze shared, rollback czasu, uszkodzony checkpoint i awarię journal. Kompilacja adaptera obejmuje oryginalny PluginConfiguration przez link. Nie zmienia produkcji. B.4.2 jest prototypem intake, nie pełnym wdrożeniem; rzeczywiste źródła i bezpieczeństwo publikacji pozostają do integracji.

## C.1 – planowanie aktualizacji przyrostowej
- B.4.2: GitHub Actions 48608811052, sukces. C.1 implementuje właściwy, indeksowany planer pracy, jeszcze nie kalkulator rekordów ani writer projekcji.
- PlanIncremental grupuje oczekujące zdarzenia po domenie i dokładnym ID źródłowym; pojedyncza seria powtórzonych callbacków wymaga jednego odczytu resolvera. Łączy wskazówki zdarzeń, dawne zależności zapisane w fingerprint/dependency oraz autorytatywne aktualne zależności zwrócone przez resolver. Uwzględnia dawną i nową rodzinę, także usunięcie (tylko potwierdzony pusty wynik, nie błąd). Dla native wolno wykorzystać wspólny indeks Family; MAL/history/watchlist pozostają prywatne. Nie czyta innych profili.
- Odczyty zależności po dokładnym prefiksie klucza SQLite, LIMIT, 256 rodzin i 4096 dotychczasowych widoków; przekroczenie limitu, nieznana domena/mapowanie lub brak checkpointu oznacza trwałą lukę z CAS (shared -> wszystkie profile). Nie przesuwa kursora, nie zapisuje projekcji. Odczyt źródła poza transakcją, ponowny CAS po odczycie; Commit musi nadal sprawdzić aktualność.
- Domain.Carousel ze specjalnym adresem obsługiwany jako sygnał widoku, bez odczytu produkcji. PreviousViews to wyłącznie stare zależności widoków; producent MUSI ponownie ocenić aktualne definicje, również dla nowych dopasowań. To nie kompletna lista nowych karuzel.
- Kontrakt: dawny indeks jest kompletny i zatwierdzony przez producenta; resolver zwraca komplet rzeczywistych rootów albo null. Nie jest to dowód autoryzacji ani automatyczne potwierdzenie kompletności źródeł. Błąd I/O/SQLite/odczytu propaguje się do hosta (nie potwierdza zdarzeń), anulowanie nic nie zapisuje. Nie wolno używać w produkcji przed integracją. Nadal otwarte: rzeczywisty resolver, odczyt rekordów, kalkulacja rodzin/karuzel, typowany writer, rebase prywatnych profili po zmianie shared, rekonsyliacja pełna, niezależna autoryzacja.
- Testy C# sprawdzają 50 tys. niezwiązanych zależności i EXPLAIN QUERY PLAN, powtórzenia epizodu, przeniesienie, usunięcie, izolację MAL i widoków, nowe zdarzenie podczas planowania, brak mapowania, limit, anulowanie, zdarzenie czasowe. To test planera na syntetycznej bazie, nie pomiar NAS ani kompletnego katalogu.
