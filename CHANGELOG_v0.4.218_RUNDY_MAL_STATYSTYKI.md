# MisioFlix 0.4.218.0 — historia rund, MAL i statystyki

- Historia oglądania pod panelem MAL (dla filmów i seriali w tej samej szynie plakatu). Zwijany podgląd liczników i postępu, szczegółowe rundy na żądanie; daty wyłącznie z zapisanych zdarzeń, zaliczenia regułą finału oznaczone osobno. Bez resetowania lub rekonstruowania starszych rund.
- Lokalne wartości statusu, rundy i liczby odcinków w istniejących kafelkach MAL, odróżnione fioletem. Rozdzielone od oficjalnych danych MAL, dokładne mapowanie NFO sezonu, bez automatycznych zapisów.
- „Aktualizuj MAL-a”: licznik i popout z porównaniem lokalnych danych z ostatnimi dostępnymi danymi MAL, powodami rozbieżności, szczegółami i istniejącym edytorem. Brak danych nie jest potwierdzoną rozbieżnością; odświeżenie po zapisie, 24 pozycje na porcję. Bez masowych odczytów z MAL.
- „Moje statystyki”: osobny popout w menu z filtrami okresu i rodzaju, aktywnością, gatunkami, ukończeniami, ocenami zapisanymi od aktywacji i ponownymi obejrzeniami. Nowy plik `viewing-statistics.json` w katalogu danych misioflix jest objęty kopią zapasową. Czas mierzony wyłącznie na podstawie obserwowanych postępów odtwarzania od uruchomienia wersji, z ograniczeniem długich przerw, pauz i przeskoków. Nie importuje Playback Reporting, nie wylicza czasu z poprzednich rund ani z długości mediów. Przy przerwach w raportowaniu czas może być niedoszacowany. Filtry statystyk uwzględniają dostęp użytkownika do biblioteki.
- Nie wprowadza resetu historii, ocen ani statusów. Reset po zakończeniu rozwoju będzie osobną operacją. Ustawienia wyglądu i karuzele bez zmian.

## Weryfikacja
- Python i Node: pełny zestaw, w tym testy nowych etykiet, odczytu na żądanie, licznika i formatowania czasu. Dodane przypadki testowe C# dotyczą pomiaru czasu, rund i izolacji użytkowników.
- Kompilacja .NET oraz testy na działającym Jellyfinie wymagają potwierdzenia po stronie GitHub/NAS (SDK niedostępne w środowisku przygotowania).
