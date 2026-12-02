# Wdrożenie 0.4.177.0

1. Upewnij się, że źródła zawierają wersję 0.4.176.0 (w tym poprawkę 175 → 176).
2. Wykonaj kopię projektu oraz pliku danych `misioflix/watch-history.json` na NAS-ie. Nie usuwaj istniejącej historii.
3. Rozpakuj ZIP do katalogu głównego projektu, nadpisując pliki. Nie ma plików do usunięcia.
4. Zbuduj przez dotychczasowy GitHub Actions. Zweryfikuj kompilację i uruchomienie `tests/watch-rounds/WatchRounds.csproj` przed instalacją DLL.
5. Zainstaluj jak poprzednie wersje i odśwież przeglądarkę. Otwórz Witch Craft Works i użyj „Odśwież z MAL”, jeśli dane są stare.
6. Sprawdź główną kartę, sezon i OVA, odcinki 1–3 (zielone), odcinki 4–12 (różowe), przycisk kontynuacji E4 i filtr „Rozpoczęte”. Dla MAL On Hold ramka główna/sezonu jest szaro-złota; dla Dropped czerwono-złota. Zachowanie zależy od prawidłowych mapowań NFO i braku wcześniejszych lokalnych zmian.

Wycofanie: przy zatrzymanym Jellyfin przywróć poprzednią DLL i, jeśli chcesz odwrócić import, kopię historii sprzed aktualizacji. Przywrócenie kopii historii usuwa zmiany od czasu wykonania kopii, więc zachowaj także bieżący plik.
