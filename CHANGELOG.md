# MisioFlix — zmiany

## 0.4.312.0 — konserwacja RAM poprzez restart Dockera

- Zamiast porządkowania metadanych: łagodne zamknięcie procesu Jellyfin, który Docker uruchamia ponownie. Wymaga jawnego opt-in MISIOFLIX_DOCKER_RESTART=1, Linux PID 1 i polityki restartu kontenera; automat domyślnie wyłączony.
- Próg konfigurowalny (domyślnie 15% fizycznego RAM NAS), kontrola co 15 minut, minimum 40 minut pracy oraz obserwowanej bezczynności; odtwarzanie, skanowanie, zadania i przygotowanie katalogu blokują restart. Nie ma limitu dobowego. Blokada pętli, jeśli po rozgrzaniu proces nie schodzi poniżej progu.
- Ręczne zlecenie przy bezczynności i osobne potwierdzone zlecenie natychmiastowe (bez progu i bezczynności, nadal z kontrolami bezpieczeństwa i minimum 5 minut rozruchu). Panel podaje RAM przed restartem, aktualny RAM i potwierdzenie zmiany procesu. Bez dostępu do Docker socket, GC lub usuwania danych.

## 0.4.311.0 — ręczna konserwacja pamięci RAM

- Administrator może wykonać konserwację natychmiast, niezależnie od cyklu automatycznego i ostatniej aktywności panelu. Odtwarzanie (także wstrzymane), skanowanie, zadania i przygotowywanie katalogu nadal blokują wykonanie.
- Wspólny mechanizm automatyczny i ręczny nie uruchamia równoczesnych porządkowań. Zachowano próg godziny nieużywania wpisów NFO i sezonów, bez wymuszania GC i bez czyszczenia katalogów. Panel pokazuje wynik operacji albo przyczynę odmowy.

## 0.4.310.0 — personalizacja wyszukiwarek i uporządkowanie kategorii

- Wyszukiwarki anime oraz filmów i seriali otrzymują wspólną, niezależną kategorię wyglądu z podglądem pełnego rzędu i ustawieniami okna. Bez własnych ustawień zachowują dotychczasowe style.
- Popouty bibliotek są ukrywane w edytorze, gdy włączono biblioteki MisioFlixa; ich zapisane ustawienia i obsługa awaryjna pozostają. Bez nowych zapytań API, zmian paginacji ani przetwarzania katalogu.

## 0.4.309.0 — pełna szerokość rzędu przy regulacji wielkości kafelków

- Wyłącznie w sekcji Kafelki — rozmiar i orientacja podgląd pokazuje całkowitą szerokość wybranej biblioteki, karuzeli lub popoutu, dopasowaną do panelu. Zmiana wielkości i orientacji kafelków pokazuje, ile zmieści się w całym rzędzie, bez zmiany skali podglądu. Pozostałe sekcje zachowują czytelne zbliżenie.
- Przy pełnej szerokości biblioteki używa tego samego pomiaru co licznik, uwzględnia marginesy i pokazuje wszystkie mieszczące się kafelki. Przy szerokich ekranach uzupełnia tylko brakujące przykładowe kafelki, bez dodatkowych zapytań API.

## 0.4.308.0 — liczba kafelków w bibliotece i logiczny podział ustawień

- Podgląd bibliotek pokazuje liczbę pełnych kafelków w jednym rzędzie całej biblioteki — z uwzględnieniem rzeczywistej szerokości, orientacji, rozmiaru, odstępów i marginesów. Jeśli biblioteka nie jest otwarta, wynik jest oznaczony jako przybliżony; dla innych widoków używa symulowanej szerokości. Karuzele nie pokazują licznika.
- Otwarcie sekcji odstępów rozpoczyna podgląd od pełnej pojedynczej karuzeli. Podgląd dwóch karuzel włącza się tylko dla suwaka odstępu między karuzelami (także resetu tego suwaka).
- Wspólny panel Nagłówek i nawigacja karuzeli obejmuje rozmiar nagłówka, sortowanie, strzałki i pasek przewijania. Przyciski Play i informacji pozostają w oddzielnej sekcji kafelków.

## 0.4.307.0 — czytelny podgląd na komputerze i tablecie

- Zamiast miniatur całej karuzeli podgląd pokazuje jej czytelny fragment w skali bliskiej 1:1. Rozmiary i odstępy kart nadal pochodzą z aktywnego szablonu, a skala podglądu nie zmienia się przy regulacji wielkości kafelka. Duże kafelki można przewijać.
- Większe okno edytora na dużych ekranach, więcej miejsca na podgląd, pionowy układ na tablecie. Powiększono także próbki ramek. Nie zmieniono symulacji pełnej szerokości telefonu ani działania strony głównej.

## 0.4.306.0 — podgląd personalizacji dostosowany do sekcji

- Podgląd reaguje już w chwili otwarcia sekcji, bez dodatkowego kliknięcia. Kolory ramek są widoczne na żywo podczas wyboru z palety i wpisywania poprawnego HEX, również przed zatwierdzeniem pola.
- Jeden kompaktowy podgląd statusu pokazuje osobno plakat oraz krawędzie odcinka. Przełącza się na aktualnie edytowaną ramkę; można również samodzielnie wybrać status. Bez siatki dziewięciu ramek na komórce i bez dodatkowych zapytań lub obrazów.
- Oznaczenia kolorów 1 i 2 odpowiadają lewej i prawej połowie plakatu. Zachowano dotychczasową kolejność krawędzi w starszym mieszanym stanie MAL/Jellyfin i opisano ją w personalizacji.

## 0.4.305.0 — personalizowane kolory ramek i legendy

- Sekcja Kolory ramek statusu oglądania: 3 pojedyncze ramki, 5 dwukolorowych (każda część osobno) oraz obrys synchronizacji MAL. Natywna paleta i edytowalne pole HEX z obsługą kopiowania/wklejania, reset pojedynczego koloru i całej palety.
- Rzadkie nadpisania kolorów w istniejącym szablonie, wspólne dla wszystkich jego widoków i kategorii. Niezmienione kolory mieszane dziedziczą kolory podstawowe. Walidacja HEX w przeglądarce i na serwerze, izolacja profili, kopiowanie i cofanie zmian.
- Jedna reguła zmiennych CSS dla plakatów, krawędzi odcinków i legendy (również mieszany stan MAL/Jellyfin). Legenda opisuje statusy, nie konkretne barwy. Bez nowych zapytań API, pollingów lub przebudowy kafelków po zmianie samej palety.

## 0.4.304.0 — osobne przyciski Wstecz i Sezon

- Natywne Wstecz nadal kieruje bezpośrednio na Home. Obok znajduje się osobny przycisk Sezon, który otwiera sezon aktualnie oglądanego odcinka (także po przejściu do następnego odcinka).
- Odczyt odcinka i jego sezonu tylko na żądanie, po kliknięciu Sezon. Bez cyklicznych zapytań lub obserwacji DOM poza odtwarzaczem. Brak sezonu nie zmienia strony ani nie zatrzymuje filmu. Zapytanie jest anulowane przy opuszczaniu odtwarzacza; zmiana materiału unieważnia odpowiedź.
- Odczyt bieżącego odcinka nie korzysta z innych urządzeń ani z zapamiętanego zakończonego odcinka. Logika oznaczania poprzedniego odcinka jako obejrzanego pozostaje bez zmian.

## 0.4.303.0 — powrót z odtwarzacza na Home

- Natywna strzałka Wstecz podczas odtwarzania przechodzi bezpośrednio na stronę główną MisioFlix, niezależnie od typu filmu/odcinka. Bez zapytań o aktualny odcinek lub sezon, historii przeglądarki, przeładowania i wymuszania zatrzymania odtwarzania.
- Zachowane przywracanie pozycji Home; ochrona przed podwójnym kliknięciem i natywne zamknięcie odtwarzacza, jeśli jego nakładka jest już na Home. Zaktualizowana nazwa opcji modułu. Niezależny moduł śledzenia następnego odcinka pozostaje bez zmian.

## 0.4.302.0 — emotki chibi filtra anime

- Trzy oryginalne rysunki: główka chibi, przekreślona główka i wesoła główka. Małe ikonki obok etykiet Z anime, Bez anime i Tylko anime, również w podglądzie personalizacji i wariancie bez toru.
- Wektory osadzone w CSS, bez dodatkowych żądań, zmian JavaScript, klasyfikacji lub działania filtrów. Stała szerokość przycisku uwzględnia szerokość ikony i odstęp.

## 0.4.301.0 — trzy tryby anime w Propozycjach

- Z anime → Bez anime → Tylko anime → Z anime. Wspólna paleta zielony/niebieski/pomarańczowy, trzy pozycje toru i stała szerokość odpowiadająca etykiecie Tylko anime, również na telefonie bez toru i w podglądzie personalizacji.
- Filtr obejmuje zwykłe i własne karuzele, popouty oraz podgląd własnej karuzeli; przecina się z pozostałymi filtrami i używa dotychczasowej klasyfikacji katalogu oraz ID bibliotek anime. Zachowanie stanu przy powrocie na Home i domyślnie Z anime.
- Bez dodatkowych żądań klasyfikacji ani zmian serwera, indeksu, danych MAL lub zapisanych szablonów.

## 0.4.300.0 — bezpieczne przewijanie personalizacji

- Wyraźniejsze separatory między regulacjami, więcej wolnego miejsca wokół suwaków i mniejszy pionowy obszar aktywny (18 zamiast 30 px).
- Dotknięcie suwaka nie zapisuje wstępnej wartości podczas przewijania. Ruch pionowy i anulowanie przywracają ostatnią zaakceptowaną wartość; celowy ruch poziomy i krótkie dotknięcie nadal działają. Zachowano natywny suwak, klawiaturę, mysz oraz historię zmian.
- Zmiana ograniczona do otwartego edytora, bez dodatkowych żądań API, zmian profilu i obciążenia Home.

## 0.4.299.0 — czytelniejsza personalizacja

- Nazwa, wartość i reset regulacji w nagłówku, suwak na pełnej szerokości poniżej. Cienkie separatory między regulacjami, większe pola dotykowe i widoczny fokus klawiatury.
- Liczba linii obok przełączników Tytuł i Opis, liczba gatunków obok przełącznika Gatunki. Szczegółowe nazwy paneli i regulacji; zachowane działanie podglądu odstępów między karuzelami.
- Wyłącznie edytor: bez zmian ustawień profilu, renderowania strony głównej, zapisu, API, cache i mechanizmu nakładania personalizacji.

## 0.4.298.0 — stabilna szerokość przełączników Home

- Audio, Napisy, Status oraz Propozycje/Biblioteki rezerwują szerokość najszerszej etykiety, niezależnie od aktualnego stanu, na wszystkich urządzeniach. Zachowany układ zawijania i kompaktowy wariant bez graficznego toru na telefonie, również w podglądzie personalizacji.
- Wyłącznie CSS: bez pomiarów JavaScript, dodatkowych zapytań API, zmian kolorów, filtrów i obsługi kliknięć.

## 0.4.297.0 — mobilne przełączniki Home

- Dwie niezależne opcje w personalizacji telefonu pionowo i poziomo: zawijanie przycisków Home do kolejnych rzędów i ukrycie wyłącznie lewego graficznego toru przełącznika. Wspólne dla Bibliotek i Propozycji w danym widoku aktywnego szablonu.
- Podgląd w edytorze, zapis i cofanie zmian przez istniejący mechanizm szablonów; domyślnie zachowany dotychczasowy układ. Bez zmian kolorów, etykiet, obsługi kliknięć, filtrów, zapytań API i widoków tabletu/komputera.
- Walidacja dwóch pól logicznych po stronie serwera i testy regresji CSS, niezależnych widoków oraz starszych konfiguracji.

## 0.4.296.0 — bezpieczna, lżejsza personalizacja

- Jeden styl dla niezmienionych ustawień aktywnego widoku; bez przebudowy CSS po identycznym odczycie, edycji nieaktywnego szablonu lub przejściu między kontami o identycznym wyglądzie.
- Ochrona odczytu i zapisu profilu przed starszymi odpowiedziami po zmianie serwera lub konta, również A/B/A. Brak cyklicznych prób odczytu w ukrytej karcie; aktualizacja po powrocie.
- Personalizacja może dołączyć wyłącznie do już rozpoczętego, uwierzytelnionego GET preferencji Home w aktywnym montażu. Home nigdy nie czeka na personalizację, nie zmienia limitu czasu i nie korzysta z nowego cache; ręczne odczyty i zapisy pozostają niezależne.
- Poprawiono usuwanie nasłuchu Escape oraz rozłączanie obserwatora podglądu po zamknięciu edytora. Zachowano wszystkie szablony, ustawienia, selektory CSS i reguły układu.

## 0.4.292.0 — mniej alokacji NAS

- Wspólny bufor i writer JSON tylko na czas pojedynczego obliczania wersji katalogu lub MAL; identyczne SHA256 i format odpowiedzi, bez dodatkowego cache.
- Jednoprzebiegowa walidacja zapisu katalogu bez podwójnego parsowania GUID; zachowane wszystkie kontrole. Wzbogacanie świeżych wierszy historią bez kopiowania całej tablicy i bez zastępowania niezmienionego wiersza.
- Zachowane atomowe zapisy i ochrona przed starszym zapisem, autoryzacja, rozgrzewka filtrów, czasy aktualizacji i kod klienta.

## 0.4.291.0 — lżejsze przywracanie widoku Home

- Odczyt geometrii każdej widocznej karuzeli tylko raz przy zapisywaniu pozycji przewijania. Zachowane wysokości, kotwica i przywracanie pozycji.
- Porównanie już współdzielonych technicznych obiektów bez ponownej serializacji JSON; różne obiekty nadal przechodzą pełne porównanie. Zachowane reguły aktualizacji statusów i kart.
- Anulowanie porzuconego odczytu gotowej Watchlist z istniejącym sygnałem katalogu. Bez zmian mechanizmów serwera, filtrów, rozgrzewki lub autoryzacji.

## 0.4.290.0 — mniej porzuconej pracy i dokładniejsze pomiary

- Anulowanie odczytów globalnego indeksu statusów, których wynik został już unieważniony; zachowane przygotowanie statusów, częściowe aktualizacje, TTL i kontrola generacji.
- Odświeżanie tylko MAL/Watchlist nie wysyła nieużywanych skrótów całego katalogu. Pełne odświeżenie nadal wysyła wszystkie skróty.
- Osobne grupy pomiarowe dla startup, validate, refresh, access, watchlist/ready i startup-mal. Brak zmian serwera lub uprawnień.

## 0.4.289.0 — przywrócenie płynnego filtrowania statusów

- Cofnięto zmianę wykonawczą 288: automatyczne przygotowywanie współdzielonego indeksu statusów oglądania po załadowaniu widocznych karuzel jest potrzebne, aby pierwsze przełączenie filtra nie wymuszało pełnego odczytu. Przywrócono dokładne zachowanie i testy 287 (odroczenie przy zajętym UI, współdzielenie, częściowe aktualizacje, TTL, izolacja użytkowników).
- Bez dodatkowych zmian w kodzie wykonawczym, katalogu dyskowym, API, NFO lub autoryzacji.

## 0.4.288.0 — mniej pracy NAS bez dodatkowych mechanizmów

- Usunięta spekulacyjna rozgrzewka globalnego indeksu statusów oglądania i jej timery. Aktualne statusy kart pozostają bez zmian; filtry, sortowania i inne funkcje wymagające pełnego indeksu nadal pobierają go na żądanie z istniejącym współdzieleniem i unieważnianiem.
- Odświeżanie katalogu nadal ustępuje bieżącym zapytaniom statusów. Brak zmian serwera, uprawnień, NFO i katalogu dyskowego.

## 0.4.287.0 — lżejszy zwykły odczyt katalogu startowego

- Przy trafieniu w prywatny snapshot pierwsze otwarcie Home pobiera autoryzowane techniczne wiersze bez agregowania UserData dla całej biblioteki. Karty i filtry nadal odczytują bieżący stan osobisty; pełna walidacja/delta i odczyt awaryjny zachowują dotychczasowe dane osobiste.
- Rozróżnienie technicznych i osobistych odczytów profilu oraz powodów odrzucenia zachowanego katalogu klienta. Bez zmian katalogu dyskowego, NFO i zasad dostępu.

## 0.4.286.0 — optymalizacja zwykłego startu i powrotu na Home

- Mniej wywołań stronicowanego API przy aktualnej weryfikacji dostępu i prywatnym katalogu startowym (800 zamiast 400).
- Jeden odczyt FileInfo na kandydata NFO zamiast osobnego File.Exists; aktualność pliku i kolejność kandydatów zachowane.
- Rozdzielone pomiary zapytań profilu, uprawnień, weryfikacji NFO oraz rzeczywistego parsowania XML. Bez przebudowy cache lub pełnego zimnego startu.
- Priorytet pierwszych karuzel i przewijania: opcjonalny refresh nie wymusza skanowania po 6 s, rozgrzewka statusów i refresh nie startują równocześnie, porzucone zapytanie dostępu jest anulowane.

## 0.4.285.0 — podłączenie aktywnego katalogu startowego

- Wspólny katalog dyskowy jest wykorzystywany również w autoryzowanym odczycie startowym i odświeżaniu z prywatną projekcją. Stan osobisty pozostaje bieżący, a NFO/MAL są weryfikowane jak wcześniej.
- Awaryjny odczyt zachowuje tryb prywatnej projekcji. Rozróżnienie trafień profilu, gotowości wspólnego katalogu i wybranej lokalizacji w diagnostyce; ścieżka wyłącznie w logu serwera.

## 0.4.284.0 — gotowy katalog Home na dysku

- Opcjonalna lokalizacja NVMe z kontrolą wolnego miejsca; wspólna pochodna projekcja katalogu i istniejący kompaktowy indeks NFO.
- Przygotowanie po starcie, aktualizacje ze zdarzeń Jellyfin, odraczanie podczas odtwarzania i narastający odstęp po błędzie.
- Aktywne Home wykorzystuje gotowe wiersze po bieżącej autoryzacji Jellyfin; zachowuje aktualne NFO i awaryjny zwykły odczyt. Brak zmian w bazie Jellyfin i prywatnych danych.
- Rozszerzona diagnostyka i procedura pomiarowa w docs/catalog-cache.md. Cel 2 s wymaga pomiaru na serwerze użytkownika.

## 0.4.283.0 — izolacja regresji startu

- Przywrócono kod wykonawczy i odpowiadające mu testy do stanu `66885d04`, po zakończeniu czyszczenia, przed dodatkowymi optymalizacjami. Cofnięto zmiany cyklu życia paginacji, personalizacji, flag językowych, statusów lokalnych oraz MAL, w tym późniejsze zabezpieczenie wyścigu sesji MAL.
- Zachowano wszystkie usunięcia nieaktualnych funkcji, plików i testów, aktywny zestaw CI, format danych, ABI oraz historię wydania 0.4.282.0. Nie przywrócono ocen społeczności ani martwych edytorów.
- Wydanie porównawcze: rzeczywisty czas startu wymaga ponownego pomiaru na instalacji użytkownika.

## 0.4.282.0 — uporządkowanie i optymalizacja

- Włączono automatyczny build gałęzi `4.168-ulepszanie` i testy C#.
- Usunięto identyczny duplikat testu menu 209/210.
- Usunięto historyczne instrukcje, nieaktualne skrypty jednorazowe i potwierdzone duplikaty testów. Przywrócono do aktywnego CI cztery regresje manifestu wydawniczego.
- Usunięto filtr, sortowanie i przesyłanie ocen społeczności. Stare definicje karuzel są odczytywane bez wycofanego zakresu; sortowanie społeczności zastąpiono „Ostatnio dodane”. Pozostałe warunki, własne oceny i MAL pozostają. Zmiana zapisuje się przy edycji układu, nie przy samym odczycie.
- Usunięto nieużywany eksperymentalny kompozytor kart, Worker, statyczną warstwę plakatu, osobny cache i testy laboratorium. Zachowano produkcyjną personalizację HTML/CSS i testy rzeczywistych reguł wyglądu; test okna weryfikuje aktywny CSS zamiast adaptera eksperymentu.
- Usunięto 10 historycznych kopii testów zastąpionych przez aktualne odpowiedniki w `tests/current/`. Jawna kontrola braku lokalnej pozycji przed rozpoznawaniem MAL zachowuje odmowę dostępu i eliminuje ostrzeżenie CS8602.
- Usunięto pozostałe 27 historycznych plików testowych starego portalu i wcześniejszej nakładki. Zachowano potrzebne kontrakty OAuth (jednorazowy state, powiązanie konta, prywatny zapis, odświeżanie tokenów) i regresję dialogu produkcyjnego oraz lokalnych zasobów w aktywnym CI.
- Usunięto cztery zastąpione skrypty Chromium (249 → 250, diagnostyka 256 → 260, start 253 → 254, synchronizacja 255 → status delta 256) i sześć powtórzonych testów metadanych wydania; zachowano wspólny kontrakt wersji oraz wszystkie scenariusze funkcjonalne w aktualnych odpowiednikach.
- Zastąpiono zamrożoną sumę SHA256 całego serwisu MAL kontrolami jedynej autoryzowanej ścieżki zapisu, metod HTTP i rzeczywistych zdarzeń formularza. Zachowano regresję odzyskiwania Home oraz istniejące testy odczytu, OAuth, archiwum i liczników MAL.
- Usunięto martwy skaner języków przez HTTP (`CalculateLanguageFlagsAsync`) oraz jego nieużywany stan `SawStreamInfo`. Aktywny natywny indeks, odczyt autoryzowany i harmonogram pozostały bez zmian. Test sprawdza aktualny indeks zamiast starej pętli pobierania odcinków.
- Usunięto dwa martwe edytory globalnych karuzel z panelu administratora, ich style, trzy nieużywane endpointy oraz dwa testy wycofanych edytorów. Zachowano działające preferencje per użytkownik, własne karuzele i role/ścieżki bibliotek. Stare właściwości konfiguracji pozostają wyłącznie do bezstratnego odczytu i zapisu dawnych konfiguracji/kopii.
- Uproszczono zwykłe karuzele gatunkowe: usunięto martwe reguły globalnych list bibliotek z obiektów i pętli filtrowania. Zachowano dokładny zapis kluczy preferencji, istniejące filtry językowe i aktywny filtr bibliotek własnych karuzel.
- Ograniczono obserwator i cykliczne próby natywnej paginacji do widocznego widoku biblioteki. Home, odtwarzacz i ukryta karta przeglądarki nie planują tych odczytów DOM; zachowano odzyskiwanie po opóźnionym montażu React i nawigacji.
- Personalizacja nie generuje dwukrotnie domyślnego CSS przy starcie ani ponownie po odczycie identycznych preferencji. W ukrytej karcie nie ponawia cyklicznie odczytu; sprawdza profil przy powrocie. Odpowiedzi wcześniejszych odczytów, także po zmianie A/B/A, nie mogą nadpisać bieżącego wyglądu.
- Wstrzymano planowanie skanów statusów obejrzeń poza widocznym widokiem oraz podczas odtwarzania. Kolejki flag językowych nie uruchamiają wówczas nowych żądań; odczyt rozpoczęty wcześniej może zasilić cache, ale nie maluje nieaktywnej karty. Po powrocie wznowienie wykorzystuje zachowane dane.
- Zabezpieczono odczyty połączenia MAL i dialog OAuth przed opóźnioną odpowiedzią po zmianie sesji oraz przed nadpisaniem nowszego żądania przez starsze. Rozpoznawanie sesji obejmuje serwer, użytkownika i token. Bez zmian w ręcznym zapisie listy MAL.
- Personalizacja wyglądu dołącza do już rozpoczętego odczytu `/home/preferences` przez Home w tej samej sesji i montażu. Po zakończeniu nie ma wspólnego cache; ręczne odświeżanie i zapis zachowują własne żądania. Klucz sesji wyglądu uwzględnia serwer.
- Moduł MAL nie planuje skanów DOM, odczytów aktywnego wznowienia, impulsów archiwum ani odświeżania lokalnego podsumowania w ukrytej karcie lub podczas odtwarzania. Po powrocie wykonuje pełną aktualizację widocznych danych, bez zmian w ręcznym zapisie MAL.
- Wydanie testowe zmian z gałęzi `4.168-ulepszanie`, bez zmiany ABI, identyfikatora wtyczki i formatu danych.

## 0.4.281.0 — punkt wyjścia

Wydanie przywraca kod 0.4.268.0 z nowym numerem wersji. Szczegóły: [0.4.268.0](CHANGELOG_v0.4.268.md). Informacje o mechanizmie kopii: [0.4.187.0](CHANGELOG_v0.4.187_BACKUPY.md).

Pełne historyczne changelogi i instrukcje instalacji są nadal dostępne w [archiwalnym drzewie Git](https://github.com/kumblip/misioflix/tree/a30f4852e8d4daab3abd5ec4f7cc6a02e4f73f66), historii commitów, tagach i [opublikowanych wydaniach](https://github.com/kumblip/misioflix/releases). Nie usunięto żadnego wydania ani tagu.

