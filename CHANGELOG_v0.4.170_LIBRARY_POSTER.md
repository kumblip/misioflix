# MisioFlix 0.4.170.0 – poprawka nakładki i nawigacji bibliotek

Baza: pełne źródła `misioflix-0.4.166.0.zip` (166 STABLE). Wersje 167–169 nie są podstawą tej zmiany.

- W natywnych siatkach bibliotek (w tym Anime PL/ENG i karty doładowane) nakładka Jellyfin `cardOverlayContainer` i jej stare przyciski są całkowicie ukryte przez CSS, niezależnie od dostępności własnego Play. Elementy pozostają w DOM, żeby nie naruszyć drzewa React i zachować natywną akcję odtwarzania.
- Kliknięcie plakatu otwiera szczegóły bieżącego elementu albo folder według jego identyfikatora oraz serwera. Obsługiwane są także karty ponownie wykorzystane przez wirtualizację. Kliknięcia własnego Play, Info, kliknięcia modyfikowane i inne widoki nie są przechwytywane przez nowy handler.
- Bez zmian w logice Play/Resume, MAL, SIMKL, NFO, karuzelach, filtrach, katalogu, diagnostyce, backendzie i workflow.
- Nowy test `tests/current/library_poster_overlay_170.cjs`. Sprawdzenie Chromium: układy 390 i 1440 px, trasy mixed/list/movies, brak niewidocznej warstwy, kliknięcie plakatu przy dostępnym i niedostępnym Play, ponowne wykorzystanie karty. Testy na odtworzonym DOM, nie na działającym serwerze Jellyfin.
