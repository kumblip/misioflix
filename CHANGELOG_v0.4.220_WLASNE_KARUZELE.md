# MisioFlix 0.4.220.0 — Własne karuzele

- Tryb Propozycje → 🎞️ Karuzele → + Własna karuzela. Bez automatycznych szablonów i propozycji.
- Kompaktowy, responsywny edytor z nazwą, typem, statusem, bibliotekami, gatunkami AND/OR/NOT, audio/napisami, zakresem lat, odcinków/sezonów, minut filmu, ocen, obejrzeń/rewatchy, dat oglądania, ulubionymi, listą Do obejrzenia i stanem aktualizacji MAL.
- Najczęstsze gatunki z katalogu w jednym wierszu, przełącznik Pokaż/Ukryj, wyszukiwanie i przewijanie pełnej listy. Zaznaczenie nie znika po zwinięciu.
- Sprawdź wyniki: liczba i maksymalnie pięć przykładowych tytułów dla bieżących filtrów. Zastosuj zapisuje projekt w edytowanej liście, Zapisz potwierdza zapis profilu na serwerze (POST i ponowny GET).
- Wspólna kolejność z karuzelami gatunkowymi, kopiowanie, edycja, ukrycie i usuwanie. Definicje w istniejącym home-preferences.json, przypisane do uwierzytelnionego użytkownika, w istniejącym backupie.
- Wszystkie główne przełączniki propozycji są łączone z warunkami własnej karuzeli (AND). Puste lub ukryte własne karuzele nie są budowane przy domyślnych ustawieniach.
- Dokończ w bibliotekach filmów/seriali/anime, gatunkowych i własnych: rozpoczęte seriale/anime z potwierdzoną liczbą pozostałych odcinków, rosnąco; remis rozstrzyga ostatnie oglądanie. Aktualna lokalna runda ma pierwszeństwo, także rewatch. Kolekcje nie mają jednoznacznego licznika odcinków, więc nie otrzymują tego przycisku.
- Dodatkowe sortowania własnej karuzeli oraz pełny popout zgodny z aktualną kolejnością i filtrami. Po ręcznym wybraniu Dokończ w zwykłej karuzeli bez wyników pozostaje możliwość powrotu do innego sortowania.
- Jedna współdzielona migawka danych dla własnych karuzel oraz Dokończ; dane dynamiczne nie trafiają do IndexedDB. Ocena osobista: Jellyfin dla pozostałych mediów, dostępna lokalna pamięć/archiwum MAL dla anime (identyfikator jak na kafelku). Nieznana ocena nie oznacza braku oceny; nieznana liczba odcinków nie jest zerem. Filtr liczby odcinków sezonu oznacza co najmniej jeden pasujący sezon, a kafelek nadal przedstawia całą produkcję.
- Bez resetu historii, ocen, statusów, statystyk, bez zapisu do MAL, bez zmiany rozmiarów plakatów w pozostałych karuzelach lub personalizacji urządzeń.

- Kompaktowe kafelki Oglądaj dalej: szerokość 180 px na komputerze, 175 px na ekranach pośrednich i 168 px na telefonie, plakat 50 × 72 px, zachowane flagi i przyciski.

Testy lokalne: 615 Python, 109 Node (w tym custom_carousels_220.cjs), responsywny edytor i zapis na symulowanym API w Chromium (1600×900, 768×1024, 390×844, 360×640, 320×568). Kompilacja .NET i rzeczywiste API Jellyfin niezweryfikowane lokalnie — brak SDK .NET.
