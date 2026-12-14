# MisioFlix United — czysta ścieżka wydajnościowa

Punkt wyjścia: wersja produkcyjna 0.4.279.0, commit 368a194f74fa792cea4ff9bb551a48d507b85681. Archiwalna gałąź united-engine-test pozostaje nienaruszona (9372d9cb7c3e3103f846dc05ae683a972e88c9b2). Nie włączamy dodatkowego eksperymentalnego silnika, dziennika/checkpointów v2, autorytatywnej publikacji manifestów ani odrębnych endpointów podglądu. Istniejące funkcje i protokół produkcyjny są punktem odniesienia.

## Zakres
Strona główna, biblioteki i kolekcje, karuzele biblioteczne/gatunkowe/własne, dwie wyszukiwarki, NFO, języki, szczegóły, odtwarzanie natywne, Oglądaj dalej, Do obejrzenia, historia/rundy, statystyki, oceny własne Jellyfin, ręczna edycja i archiwum MAL, ramki, personalizacja urządzeń, aktualizacje i kopie zapasowe. Nie dodajemy wyświetlania ocen społeczności do kafelków ani szczegółów. Istniejący warunek/sortowanie według oceny społeczności w kreatorze pozostaje, ponieważ jest odrębną funkcją.

## Wspólna baza
SQLite i IndexedDB w dotychczasowym formacie; nie usuwamy baz, danych użytkowników, migracji ani fallbacków koniecznych do zachowania funkcji. Jellyfin odpowiada za uprawnienia, biblioteki i odtwarzanie. Nie zmieniamy autoryzacji ani treści wire, schematu bazy lub rev/hash.

## Pierwsze przeniesione optymalizacje
- SHA-256 na HTTP: ograniczone wielokrotnego użytku bufory; dokładnie te same skróty. Nie rezygnujemy z kontroli istniejących danych, nie dodajemy nowych.
- Zamrażanie świeżo odczytanych obiektów JSON bez powtórnego sprawdzania ich stanu.
- Odczyt IndexedDB: łączenie sąsiadujących potrzebnych kluczy współdzielonych w porcje, bez odczytywania obcych wartości. Niezależne odczyty nagłówka i rekordów w tej samej transakcji. Ten sam wynik bajtowy i dotychczasowy mechanizm autoryzacji.
- Karuzele: użycie już dostępnego rekordu i zakresu biblioteki, bez ponownego store.get dla każdego kandydata. Jednokrotne zebranie gatunków.
- Testy produkcyjnych funkcji oraz osobny pomiar rzeczywistego Chromium na identycznych danych. Żadnej publikacji wydania z tej gałęzi.

## Następne kroki
1. Weryfikacja powyższego i rzeczywistego Jellyfin.
2. Mały odczyt potrzebnych rekordów zamiast pełnej hydratacji przy pierwszym widoku, na istniejącym katalogu. Nie kopiować wcześniejszych mechanizmów publikacji.
3. Selektywne aktualizacje i pomiary pamięci, czasu do pierwszego kafelka i plakatu na słabym urządzeniu.
4. Regresja wszystkich funkcji, dopiero potem migracja.

## Równoległe wznowienie na urządzeniu
Odczyt samej rewizji z istniejącego rekordu IndexedDB uruchamia dotychczasowe żądanie sync równolegle z odtwarzaniem katalogu. Rewizja jest tylko wskazówką transportu, nie uprawnieniem. Odpowiedź delta/unchanged bez zgodnej, zweryfikowanej podstawy powoduje jedno ponowienie z prawidłową rewizją lub pełną odpowiedź. Brak nowych tabel, endpointów, checkpointów i zmian formatu. Testy obejmują zmianę profilu, uszkodzenie rekordu i odmowę dostępu. Benchmark z kontrolowanym opóźnieniem transportu mierzy zależność operacji, nie rzeczywisty serwer.

## Selektywna pierwsza strona SQLite
Istniejący indeks carousel_members wybiera maksymalnie 26 identyfikatorów (25 + pozycja sprawdzająca dalszą stronę). Odtwarzane są wyłącznie ich rekordy i relacje, a nie pełny katalog ani archiwum MAL. Istniejący endpoint /home/shelf może jawnie poprosić o tę ścieżkę parametrem unitedPage=true, latest, startIndex=0. Uprawnienia potwierdza natywne Jellyfin. Nieobsługiwane przypadki (ograniczenia polityki, Folder, zależności kolekcji, zmiana rewizji) zwracają 409 i pozostają na dotychczasowym pełnym odczycie. Brak nowej bazy, tabeli, indeksu, endpointu lub zmiany protokołu sync. Integracja wyświetlania na stronie głównej pozostaje kolejnym podetapem; nie deklarujemy jeszcze przyspieszenia pierwszego plakatu.

## Pierwsza karuzela na stronie głównej
Zimna lista bibliotek korzysta z istniejącego /home/libraries, zamiast czekać na całą generację. Pierwsze strony nieprzefiltrowanych karuzel latest mogą korzystać z selektywnego odczytu (maksymalnie trzy jednocześnie). Kolejne karuzele nie mają limitu liczby i nie czekają na zamknięcie partii. 409 wraca do dotychczasowej synchronizacji; odmowa dostępu nie jest obchodzona. Wczesny wynik nie jest zapisywany jako katalog ani zachowywany jako zweryfikowana karuzela. Po synchronizacji pierwsza strona jest uzgadniana z istniejącym odczytem; paginacja najpierw uzgadnia kolejność. Inne sortowania, kolekcje, filtry i ciepła ścieżka pozostają bez zmian. Nie deklarujemy jeszcze pomiaru czasu pierwszego plakatu.

## Selektywne kolekcje (latest)
Ta sama metoda SQLite obsługuje BoxSet globalnie i w rzeczywistej bibliotece kolekcji. Wybiera tylko pierwszą stronę oraz jedną pozycję lookahead. Natywny Jellyfin potwierdza dostęp do ID, zakres biblioteki (jeśli dotyczy) i aktualną liczbę elementów kolekcji; przy niezgodności wracamy do dotychczasowego odczytu. Nie hydratyzujemy rekordów członków kolekcji. Istniejące /home/collections i /home/shelf z unitedPage=true, bez nowych tabel i endpointów. Losowanie i filtrowanie pozostają bez zmian.

## Selektywne karuzele gatunkowe i własne po autoryzacji katalogu
Wspólne filtry są obliczane tylko dla członków aktualnie skonfigurowanych karuzel, z pamięcią wyniku w obrębie jednego renderowania. Nie odczytujemy drugi raz tego samego indeksu członkostwa bez dodatkowego filtra językowego. Fallback ogranicza kandydatów do istniejącej puli. Własne karuzele czytają fakty i plan bezpośrednio z aktywnego katalogu przez ID; grupy sezonów powstają tylko przy warunku na liczbę odcinków sezonu. Odczyt statusów dla wskazanych ID nie buduje globalnej mapy. Przy zmianie generacji adapter faktów wygasa. Nie zmieniono sortowania, predykatów, formatu bazy ani protokołu. To optymalizacja po autoryzacji pełnego katalogu; zimny pierwszy widok propozycji nadal wymaga synchronizacji.

## Historia i Dokończ po ID członków karuzeli
Zwykła karuzela gatunkowa i przefiltrowana biblioteka odczytują historię tylko swoich członków. Dokończ pobiera fakty wyłącznie dla puli danej karuzeli. Pełny widok historii nadal korzysta z pełnego indeksu; częściowy wynik nigdy nie trafia do jego cache. Zachowano dokładne sortowanie i reguły kwalifikacji. Benchmark Chromium porównuje także odczyty 80 ID na katalogu 12 tys. rekordów.

## Zimny odczyt propozycji – serwer
Istniejący /home/recommendation-cards przyjmuje opcjonalny carouselKey dla pierwszej strony. Odczytuje tylko jeden zapisany indeks członkostwa (dla bitsetu wyłącznie uporządkowane ID), losuje pierwsze ID lub wybiera najnowsze przez SQLite. Natywny odczyt kart autoryzuje wszystkie wybrane ID, w tym aktualne odznaki kolekcji. Porównanie reguł z bieżącymi preferencjami, bibliotek, polityki i rewizji zabezpiecza przed zmianami w trakcie odczytu. Brak lub niezgodność zwraca 409, bez budowania drugiego katalogu. Początkowo tylko losowe/najnowsze, bez czasowych warunków days i oczekujących zmian MAL; pełne dotychczasowe reguły pozostają dostępne po synchronizacji.

## Zimny odczyt propozycji – strona główna
Po odczytaniu preferencji i bibliotek pełna synchronizacja oraz widoczne pierwsze strony zapisanych propozycji mogą trwać równolegle. Korzystamy z tych samych kontrolek i renderera kafelków, limitu trzech odczytów oraz obserwatora widoczności. Zapisany losowy prefiks jest używany tylko w obrębie bieżącego otwarcia i przecinany z pełną autoryzowaną pulą. Sortowanie, pełny widok i dalsze strony pozostają nieaktywne do zakończenia synchronizacji. Zmiana filtrów, sesji albo mutacja usuwa wcześniejsze strony i anuluje żądania. Brak zapisanego indeksu nie blokuje zwykłego uruchomienia. Nie powstaje dodatkowy katalog ani trwały cache pierwszych stron.

## Przekazanie pierwszych stron i Kontynuuj oglądanie
Po autoryzacji pełnego katalogu odłączone, poprawnie załadowane plakaty z pierwszych stron trafiają do istniejącej ograniczonej puli obrazów. Nowy kafelek nadal korzysta wyłącznie z autoryzowanej aktualnej karty; nie przenosimy starych danych ani obsługi zdarzeń. Anulowanie lub zmiana filtrów nie przekazuje obrazów. Własne karuzele korzystają z natychmiast dostępnych faktów w tym samym renderowaniu, zamiast usuwać i ponownie tworzyć sekcje. Kontynuuj oglądanie równolegle korzysta z istniejącego natywnego odczytu postępu na zimnym starcie; wynik pełnego katalogu zawsze ma pierwszeństwo, późny wynik jest odrzucany, a identyczna odpowiedź nie przebudowuje kafelków. Brak nowych tabel i endpointów.

## Do obejrzenia – gotowa zwinięta karuzela
Na zimnym uruchomieniu istniejący /home/watchlist/ready może wcześniej odsłonić nagłówek własnej listy. Nie importuje MAL, nie hydratuje kart i nie zastępuje pełnego autoryzowanego wyniku. Niegotowy lub spóźniony wynik jest ignorowany, zmiana profilu/mutacja anuluje zastosowanie wyniku, a błąd synchronizacji usuwa tymczasowy nagłówek. Po rozwinięciu działa dotychczasowy odczyt kart. Test rzeczywistego Jellyfin sprawdza zapisaną pozycję planu, zgodność z United, izolację drugiego konta i brak dostępu bez autoryzacji.

## Pełna strona i aktualizacje przyrostowe
CI uruchamia natywną stronę Jellyfin z wstrzykniętymi zasobami w Chromium (390×844, CPU ×4, opóźnienie 0,040 s, 5 Mb/s). Oddzielny świeży kontekst ma sesję logowania, ale nie bazę IndexedDB; mierzymy pierwsze kafelki, rzeczywisty plakat i pełne kontrolki karuzeli. To emulacja, nie fizyczny telefon. Test prywatnej mutacji porównuje odpowiedź delta z pełnym katalogiem i niezmienionym drugim profilem. W rzeczywistym IndexedDB test liczy operacje zapisu pojedynczej prywatnej zmiany. Dekoder łączy ustalanie zmienionych rekordów z istniejącą pętlą budżetu; wszystkie kontrole relacji, skrótów i formatu pozostają.

## Retencja RAM – trzy godziny aktywności urządzenia
Odtwarzanie jest aktywnością; operacja synchronizacji lub oczekujący zapis nie przedłuża już retencji o kolejne trzy godziny. Po przekroczeniu terminu pozwalamy aktywnej operacji się skończyć, następnie zwalniamy RAM, również prywatne DTO Kontynuuj oglądanie i listę bibliotek. IndexedDB pozostaje, bez usuwania danych. Następna rzeczywista aktywność ponownie uruchamia istniejącą autoryzację. Test wirtualnego zegara sprawdza termin, przedłużenie przez aktywność, odtwarzanie, kończącą się synchronizację i wznowienie.

## Rozbicie pełnego pomiaru startu
Pełny test zapisuje moment dostępności sesji, montażu strony MisioFlix, pierwszego kafelka i plakatu oraz zakończenia synchronizacji. Drugi świeży kontekst stosuje dokładnie tę samą wersję aplikacji, wymuszając 409 tylko dla opcjonalnych pierwszych stron propozycji. Oba ramiona mają tę samą regułę routingu i ograniczenia CPU/łącza; pozostałe odpowiedzi pochodzą z rzeczywistego Jellyfin. To porównanie mechanizmu pierwszych stron, nie pełne porównanie z wersją produkcyjną ani pomiar fizycznego telefonu. Nie stawiamy progu czasowego w CI z powodu różnic runnerów.

## Aktualizacja istniejących indeksów po zmianach prywatnych
Jeżeli zweryfikowana poprawka dotyczy tylko planu lub natywnej oceny, nagłówek nie zmienił się, żaden skonfigurowany warunek nie zależy od zmienianego pola i termin czasowego indeksu jeszcze nie upłynął, zachowujemy dotychczasowe członkostwo bez deserializacji całego katalogu. Inne przypadki korzystają z normalnej materializacji. W jej trakcie obliczamy dokładną długość reprezentacji ID/bitsetu bez serializowania obu wariantów. Test porównuje skrót pełnego niezależnego katalogu z wynikiem poprawki (warunek planu, oceny, brak oceny i brak zależności). Widoki biblioteczne o lokalnym predykacie wykorzystują istniejący mechanizm pendingIds również przy dostępnej materializowanej liście. Nie zmieniono autoryzacji, formatu, schematu ani kontraktu odpowiedzi.

## Odświeżanie tylko zainteresowanych widoków prywatnych
Przy scaleniach zmian United wykorzystujemy istniejące domeny watchlist/membership. Zwinięta lista Do obejrzenia nie odczytuje całego indeksu po niezwiązanej zmianie oceny/metadanych; jej stan nadal odświeża się po zmianie planu, zakresu, nagłówka albo nieznanym typie zdarzenia. Rozwinięta lista zachowuje dotychczasowe odświeżanie kart. Kontynuuj oglądanie reaguje również na zmianę danych produkcji już obecnej na liście, bez wymogu zmiany nagłówka. Nie zmieniono transportu ani danych użytkownika.

## Etap 6a – usuwanie starej ścieżki listy Do obejrzenia
Usunięto prywatny cache listy (pięciominutowa retencja, obietnice, stare liczniki) oraz dawną kolejkę łączenia listy z propozycjami. Lista i propozycje korzystają z tej samej autoryzowanej generacji United; odczyt gotowości zwiniętego nagłówka pozostaje niezależny. Usunięto też nieużywaną funkcję fetchCurrentCatalog i nieużywany walidator starego odświeżania MAL. United i jego adapter są wymaganymi zależnościami Home; bez nich nie uruchamiamy drugiego katalogu. Zachowano odpowiedzi 410 dla starych klientów oraz natywne ścieżki potrzebne dla bibliotek i autoryzacji.

## Etap 6b – jeden odczyt kart propozycji
Usunięto drugi cache DTO kart, limit 4096 wpisów/24 MiB, 45-sekundowy TTL, kolejkę dwóch partii, osobną deduplikację i jej unieważnienia. Kafelek jest zawsze aktualnym obiektem autoryzowanego United; brak autoryzacji lub zmiana widoku nie prowadzi do natywnego ponowienia starej kolejki. Zachowano paginację 10/25, tożsamość obiektów w tej samej generacji, ponowne użycie istniejących węzłów i plakatów oraz odrzucanie spóźnionych odpowiedzi. Natywna funkcja serwera nadal obsługuje selektywny start, a mechanizmy kart bibliotek starszego typu nie zostały usunięte bez weryfikacji. Zastąpiono testy wycofanego cache testami faktycznego United i regresji DOM.

## Etap 6c – usunięcie drugiego indeksu statusów oglądania
Usunięto dawny cache pełnych statusów z 5-minutowym TTL, listę brudnych ID, osobne pobrania różnicowe i kolejkę rozgrzewania. Statusy są odczytywane z tej samej autoryzowanej generacji United na żądanie filtrów. Pozostaje wyłącznie pochodny wynik filtrowania, uwzględniający ramki MAL, oraz odświeżanie zainteresowanej biblioteki. Nie uruchamiamy już odczytu całej mapy statusów tylko po to, aby rozgrzać cache lub policzyć stary licznik diagnostyczny. Testy obejmują zmianę/ usunięcie statusu, izolację generacji, odmowę dostępu, odświeżanie biblioteki i brak starej kolejki.

## Etap 6d – usunięcie powielonego cache metadanych i kart
Usunięto przeglądarkowy magazyn skrótów i DTO kart (do 96 MiB), jego warianty, ostatnie strony, dodatkowy cache pól technicznych (do 8 MiB), osobne liczniki i synchronizację cardSync w kliencie. Jeden gateway odczytu kieruje obsługiwane odczyty do autoryzowanego United, a pozostałe działania do istniejącego natywnego endpointu. Widok biblioteki nie może już pobrać starej karty z zapasowego cache przy braku aktualnej autoryzacji. Warianty biblioteczne, pula plakatów i wirtualizacja pozostają. Serwerowy format cardSync pozostaje na razie dla zgodności z wcześniejszymi otwartymi klientami; nie jest używany przez nowy Home. Żadna baza lub dane użytkownika nie zostały usunięte.
