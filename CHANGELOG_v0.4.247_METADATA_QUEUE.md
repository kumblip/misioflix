# MisioFlix 0.4.247.0 — kolejka metadanych i Infinite Scroll

Aktualizacja źródłowa z 0.4.246.0. Nie wymaga poprzedniej paczki prototypowej. Wypakować do głównego katalogu repozytorium i uruchomić dotychczasowe CI/release. Nie jest to gotowa DLL.

## Zmiany produkcyjne
- Trafienia w cache metadanych i odpowiedzi serwera nie dekorują kart synchronicznie w `queueMetadata`/`flushMetadata`. Zadania są scalane i wykonywane w porcjach maksymalnie 8 kart, z budżetem 6 ms sprawdzanym między kartami (nie jest to twardy limit pojedynczego malowania).
- W `/mixed` kontrola montowania i geometrii listy odbywa się raz na porcję, przed zapisami DOM. Zadania czekają na bezpieczny montaż; po ograniczonej liczbie prób obserwacja może je ponownie podjąć. Kontrola identyfikatora oraz konta pozostaje aktywna.
- Powtórne żądanie tego samego identyfikatora dołącza do trwającej partii metadanych. Odpowiedzi ze zmienionego konta są odrzucane. Zmiana konta czyści kolejkę i cache.
- Odstępy planowania pobierania metadanych zmniejszone z 750/350 ms do 50 ms. Nadal maksymalnie jedno aktywne żądanie, maksymalnie 18 identyfikatorów na partię (zgodnie z serwerem).
- Oddzielne pomiary diagnostyczne: `client.drainMetadataPaint`, `library-scroll.buildCards`, `library-scroll.appendCards`, `library-scroll.queueAdded`.
- Nie zmieniono CSS, układu, sposobu rysowania oznaczeń ani serwerowych reguł oglądania. Pozostawiono dotychczasową natywną nawigację Jellyfin.

## Weryfikacja
- 615 testów Python, 128 skryptów Node.js: zaliczone (`python tools/run_tests.py`).
- Chromium: 100 kart z cache, 100 nakładek, 14 odczytów geometrii listy; brak synchronicznego dekorowania przy dodawaniu; współdzielenie trwającego żądania i izolacja po zmianie konta. Test z symulowanym API, nie rzeczywisty serwer (`python tools/test_metadata_queue_247_browser.py`).
- Chromium: 711 natywnych kart, poprawne położenia 711 przycisków i kliknięcie informacji; oba popouty po 300 kart, bez nakładania na 4 rozmiarach okna.
- Nie zweryfikowano kompilacji .NET 10 (brak SDK), rzeczywistej biblioteki ani czasu kompletnego ładowania na serwerze użytkownika.

## Zakres ograniczony
Nie jest to wdrożenie silnika jednej bitmapy. Nie zawiera prototypu, wirtualizacji, trwałego cache bibliotek ani pełnego przejęcia natywnych ekranów Jellyfina. Brakuje zweryfikowanego adaptera wyglądu i funkcji; eksperyment pozostaje poza wydaniem. Celem tej paczki jest poprawienie bieżącego ładowania bez wymuszania zmiany wyglądu lub funkcjonalności. Wynik wydajnościowy w rzeczywistej bibliotece wymaga pomiaru.
