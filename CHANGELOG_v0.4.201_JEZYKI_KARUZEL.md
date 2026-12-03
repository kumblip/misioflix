# MisioFlix 0.4.201.0 — języki karuzel gatunkowych

- Komputer (od 1000 px): dostępne gatunki po lewej, pionowa lista wybranych karuzel po prawej. Na telefonie dotychczasowy układ pionowy.
- Przy każdej karuzeli niezależny wielokrotny wybór języków: Wszystkie, Dźwięk PL, Napisy PL, Dźwięk inny, Napisy inne. Wszystkie zaznacza cztery opcje i nie ogranicza lokalnej puli; przy zawężeniu wystarczy jedna potwierdzona opcja (OR). Co najmniej jedna opcja musi pozostać zaznaczona.
- Wspólne filtry audio/napisów, anime i stanu oglądania nadal obowiązują. Aby filtrować tylko według języków konkretnej karuzeli, ustaw wspólne audio i napisy na Wszystkie. Nie zmieniono ich dotychczasowych wartości domyślnych.
- Zapis do istniejącego home-preferences.json, potwierdzany przez GET. Starsze preferencje bez pola GenreLanguages oznaczają Wszystkie. Usunięcie karuzeli usuwa jej lokalny filtr. Obsługa pojedynczych i łączonych gatunków AND/OR, przeciągania oraz pustego wyboru zachowana.
- Ten sam indeks language-flags-index.json gromadzi także potwierdzone ścieżki inne niż PL, podczas istniejącego odświeżania. Nie ma nowych skanów przy renderowaniu karuzel. Stary indeks nadal działa; komplet nowych pól uzyskasz po odświeżeniu indeksu języków (ręcznie lub zgodnie z harmonogramem), a następnie katalogu propozycji. Brak danych nie jest uznawany za potwierdzenie ścieżki. Zmiana schematu pamięci podręcznej katalogu z v11 na v12 powoduje jednorazowe pobranie danych.
- Pozostają istniejący rozdział bibliotek i propozycji, wybór tylko zaznaczonych karuzel, opóźnione rozgrzewanie pełnych katalogów oraz kopie zapasowe.

Testy: 598 Python, 94 Node, Chromium 320/390/1280/1920 (symulowane API). Kompilacja .NET i rzeczywista integracja Jellyfin wymagają sprawdzenia na GitHubie/NAS-ie. Wersja rozwojowa, nie STABLE.

## Automatyczna publikacja GitHub (uzupełnienie tej samej wersji)

- Jeden commit kompletu wypakowanych źródeł na `main` uruchamia automatycznie workflow publikacji; nie trzeba klikać „PUBLIKUJ”.
- Numer z `meta.json` jest numerem wydania. Nie zwiększamy go przy ponownych pushach tej samej wersji ani nie publikujemy starszego źródła pod nowym numerem.
- Testy Python, Node i C#, kompilacja .NET, ZIP i sumy kontrolne pozostają obowiązkowe przed release. Manifest Jellyfin jest zapisywany dopiero po udanym wydaniu.
- Ponowny przebieg może uzupełnić brakujący manifest z istniejącej paczki, bez nadpisywania tagu i plików release. Niespójne stare tagi lub szkice wymagają kontroli administratora.
- Workflow build pozostaje niezależnym CI i może działać równolegle. `GITHUB_TOKEN` z `contents: write` służy do publikacji i zapisu manifestu; nie trzeba dodawać własnego tokenu.
- Nie zmieniamy autoUpdate wtyczki, nie oznaczamy tej wersji jako STABLE. Publikacja nie oznacza automatycznej instalacji na NAS.
