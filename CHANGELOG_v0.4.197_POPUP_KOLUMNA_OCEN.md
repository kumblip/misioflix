# MisioFlix 0.4.197.0 — ergonomia popupu i karuzeli Do obejrzenia

- Panel osobistej oceny Jellyfin lub pełny podgląd/edytor MAL przeniesiony do kolumny pod plakatem. Na wąskim ekranie kolumna plakat + ocena znajduje się nad gatunkami i opisem. Wykorzystano istniejące funkcje i uprawnienia; brak dodatkowych odczytów lub zmian API.
- Przyciski popupu mają spójny styl i wysokość 40 px, subtelnie różne tła. Dolny pasek wykorzystuje równe kolumny, na telefonie po dwa przyciski w wierszu; natywna struktura odtwarzania pozostaje zachowana.
- Tylko karuzela Do obejrzenia: gatunki przeniesione spod flag na osobny, nieklikalny wiersz pod obrazem, przed tytułem. Małe litery, mała czcionka, wielokropek przy braku miejsca, pełny tekst w title. Opisy nadal wyłączone, flagi bez zmian.
- Nie zmieniono synchronizacji, historii, uprawnień, schematu danych ani pozostałych karuzel. Personalizacja karuzel pozostaje następnym etapem planu.

Testy: aktywny zestaw Python/Node, layout w Chromium na symulowanym DOM/API (320/390/1280/1920 px). Brak testu na rzeczywistym NAS i kompilacji .NET w tym środowisku.
