# MisioFlix 0.4.276.0 — optymalizacja United

Baza: pełne źródła 0.4.275.0. Diagnostyka 29: 2157 lokalnych odczytów, 970,89 ms; pozytywne grupowe potwierdzenie 1963 krawędzi. Diagnostyka 30: dwa pakiety delta, po jednym zmienionym rekordzie, ale jedna pełna projekcja 10031 ms; jedna nieudana synchronizacja.

## Zmiany
- Szybki start dla dotychczas dopuszczonych nieograniczonych polityk: nie odczytuje ponownie lokalnego obiektu, jeśli typ jest potwierdzony przez żywe zapytanie ID i wszystkie zapisane przynależności są pozytywnie potwierdzone w autoryzowanych bezpośrednich widokach. Foldery zastępcze, brak krawędzi i niepotwierdzone krawędzie nadal wymagają odczytu lokalnego. Kolekcje, relacje, polityka i końcowy ticket są nadal weryfikowane.
- Przy aktualizacji rodziny produkcji pobieranie stron w falach maksymalnie trzech zapytań, z sekwencyjną walidacją i aktualizacją stanu porównawczego. Nie pomijamy weryfikacji pozostałych rekordów.
- Jedna spójna obserwacja zewnętrznych źródeł na wejściu do aktualizacji rodzinnej. Jeśli przed rozpoczęciem kosztownej pełnej projekcji zmieniła się generacja albo znany stempel źródeł, porzuć przestarzałą próbę i wykonaj najwyżej jedno nowe, uwierzytelnione żądanie. Nie usuwa to bezpiecznego fallbacku przy rzeczywistej zmianie strukturalnej; nie jest gwarancją naprawy każdego powrotu z odtwarzacza.
- W przeglądarce przy ponownym przesłaniu rekordów użyj istniejącego, zweryfikowanego obiektu wyłącznie przy dokładnej zgodności identyfikatora, skrótu i surowego JSON. Nadal obowiązują kontrole relacji, manifestu i zakresu profilu. Bez zmian formatu IndexedDB.
- Diagnostyka: pominięte/wykonane lokalne odczyty, porzucona projekcja, wyścig generacji, rozbieżności MAL (połączenie/archiwum), język, konfiguracja, karuzele, pliki resume, pliki NFO/media/katalogi, nieoczekiwane dane natywne i struktura stron; osobno przygotowanie zapisu IndexedDB i transakcja. Tylko stałe etykiety, bez ścieżek, identyfikatorów i zawartości źródeł w raporcie. Dane porównawcze w RAM, nie w formacie bazy ani odpowiedzi.

## Weryfikacja
- 753 testy Python, 152 skrypty Node; nowe testy kontraktów źródłowych. Kompilacja .NET i rzeczywista autoryzacja/wydajność wymagają CI i NAS.
- Cel: pierwszy pełny odczyt gotowego United poniżej 1 s; brak kosztownej niepotrzebnej projekcji przy powrocie z filmu. Wyniki 276 nie są jeszcze zmierzone.
- Nie zmieniono workflow, manifestu, schematu SQLite, historii, MAL, zasad publikacji ani harmonogramu odświeżania. Nie optymalizowano jeszcze zwykłego ponownego otwierania przeglądarki; zapis IndexedDB ma dokładniejsze pomiary, nie zmieniono algorytmu zapisu.
