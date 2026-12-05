# MisioFlix 0.4.243.0 — rozszerzona diagnostyka wydajności

Punkt przywracania: pełny kod 0.4.242.0, przed zmianami wydajnościowymi.
Kopia źródeł nie zastępuje kopii danych Jellyfin/MisioFlix, konfiguracji i historii.
Ta wersja nie zmienia funkcji bibliotek, sposobu renderowania, filtrów, historii ani synchronizacji MAL.

## Jak zbierać dane

1. Zainstaluj 0.4.243.0, uruchom ponownie Jellyfin i odśwież przeglądarkę.
2. W ustawieniach wtyczki MisioFlix otwórz **Diagnostyka wydajności**. Upewnij się, że moduł „Diagnostyka przeglądarki” jest włączony.
3. Kliknij **Włącz**, następnie **Wyzeruj**, jeśli serwer był już w trybie diagnostyki. Otwórz Home w tej samej karcie bez F5. Odczekaj kilka sekund.
4. Wejdź do dużej biblioteki (Anime PL). Poczekaj na pierwszy ekran; przewijaj normalnie do kolejnych partii, potem szybko w dół i z powrotem. Przy zacięciu kliknij **Zacięcie** na małym pasku, przy ważnym etapie **Znacznik**. Nie odświeżaj strony. W osobnej sesji porównawczej warto powtórzyć na mniejszej bibliotece, w wyszukiwarce, popoucie, szczegółach i podczas odtwarzania.
5. Kliknij **Stop** na pasku, aby zachować i zatrzymać pomiar przeglądarki; w razie potrzeby wcześniej kliknij **JSON**, aby pobrać raport przeglądarkowy. Wróć do tego samego panelu administracyjnego i kliknij **Eksport JSON**. Raport zawiera przeglądarkę i serwer. Następnie kliknij **Wyłącz i wyczyść**. Nie klikaj Wyzeruj ani Wyłącz przed eksportem.
6. Udostępnij wyeksportowany plik `MisioFlix-diagnostics.json`, a nie pełny surowy log konsoli czy HAR, które mogą zawierać dane autoryzacji.

## Dane raportu (schemat 2)

- Przeglądarka: rozmiary viewportu i DPR, liczba rdzeni i przybliżona pamięć urządzenia jeśli dostępne, metryki nawigacji bieżącego dokumentu; co 5 sekund oraz przy znaczniku/zmianie trasy: liczba elementów DOM, kart natywnych, doładowanych i Home, overlay, flag, SVG, canvas, lazy-hidden, przycisków natywnych i playedIndicator; próbki heap JS jeśli dostępny; aktywność, odstępy requestAnimationFrame, klatki powyżej 25/50/100 ms, długie zadania, layout shifts, błędy JS, odrzucone obietnice, przybliżona atrybucja do modułu i dozwolonego typu błędu; przy odtwarzaniu bufor przed aktualną pozycją, gotowość, utracone klatki i zdarzenia buforowania, jeśli przeglądarka udostępnia dane.
- 66 nazwanych punktów pomiaru kodu MisioFlix: renderowanie i dekorowanie kart, metadata, lokalne statusy, flagi, MAL, Home, wyszukiwarki, personalizacja, szczegóły i obsługa biblioteki, w tym 19 własnych callbacków obserwatorów (liczba wywołań, rekordów, dodanych/usuniętych węzłów bez treści). Pomiary w przekrojach tras i okien czasowych. Paginacja: liczby resetów, konfiguracji, weryfikacji, zapytań, powtórzonych offsetów w tej samej wizycie, zwróconych i dodanych kart oraz awarii.
- Sieć: Resource Timing dla zakończonych zasobów (jeżeli wspierane), grupy endpointów MisioFlix, Jellyfin Items, plakatów, mediów, Enhanced i inne. Agregaty opóźnień i rozmiarów transferu, DNS/połączenia/TTFB/pobrania i HTTP gdy przeglądarka udostępni. Zero transferu z niezerowym body jest wskazówką, nie dowodem trafienia cache. Nie przechwytujemy nagłówków, ciał, adresów ani parametrów.
- Serwer: 29 odczytowych akcji API MisioFlix, liczby powodzeń, błędów i anulowań, czas łączny i ostatnie 256 udanych pomiarów (średnia, P95, maks.). Stan procesu Jellyfin przy eksporcie, CPU od włączenia/zerowania, pamięć procesu, zarządzana, GC i ThreadPool jeśli system udostępni. Serwer zbiera agregaty wszystkich użytkowników, bez rozdzielenia na konta; natywne akcje Jellyfin nie są mierzone wewnątrz serwera.

## Zasady i ograniczenia

- Domyślnie wyłączone. Brak automatycznej wysyłki, trwałego zapisu danych przeglądarki, raw URL, tokenów, tytułów, ścieżek, identyfikatorów i treści błędów. Zmiana użytkownika/serwera czyści lokalną sesję. Eksport jest ręczny; admin zachowuje kontrolę nad diagnostyką serwera.
- Maksymalnie godzina aktywnego pomiaru przeglądarki, maksymalnie 720 próbek osi czasu (w tym ręczne), 128 znaczników i ostatnie 256 próbek każdej metryki. Stop zachowuje raport, Wyzeruj/Wyłącz usuwa. Pełne F5 traci lokalny raport; diagnostyka serwera pozostaje włączona do ręcznego wyłączenia/restartu.
- Pomiary włączone mają własny narzut, raport zawiera `samplerMs`. Czasy zagnieżdżonych operacji zachodzą na siebie, a funkcje async obejmują oczekiwanie; nie sumować ich jako CPU. Resource Timing przypisuje zakończone zasoby do aktualnej trasy, co przy przejściach może dać przesunięcia; offsety liczone w obrębie jednej wizyty i mogą wynikać z celowej zmiany filtra. Nie wszystkie aborty, statusy HTTP, pamięć czy długie klatki są widoczne na każdej przeglądarce. Nie jest to profil CPU/GPU ani rejestr całej aktywności wszystkich wtyczek. W razie potrzeby uzupełnić profil narzędziami deweloperskimi.
- Zasady odtwarzania i danych bez zmian. Nie ma globalnej podmiany fetch/MutationObserver.
- Konsola (opcjonalna): `MisioFlixDiagnosticSession.mark('lag')`, `MisioFlixDiagnosticSession.snapshot()`, `MisioFlixDiagnosticSession.export()`, `MisioFlixDiagnosticSession.pause()`. Zalecane włączanie/wyłączanie z panelu administracyjnego, nie z konsoli, aby objąć też serwer.
