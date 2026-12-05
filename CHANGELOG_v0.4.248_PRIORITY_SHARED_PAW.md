# MisioFlix 0.4.248.0 — priorytet widocznych kart, liczniki i wspólna grafika łapek

Aktualizacja źródłowa z 0.4.247.0 (produkcyjnej, nie prototypowej). Wypakować do głównego katalogu repozytorium i uruchomić zwykłe CI/release. Nie jest to gotowa DLL. Nie trzeba usuwać żadnych plików.

## Trzy połączone zmiany
- Kolejki pobierania i malowania metadanych preferują aktualnie widoczne karty. Oddzielny IntersectionObserver śledzi tylko oczekujące zadania i zwalnia obserwacje po wykonaniu. Priorytet zmienia się po przewinięciu; najstarsze zadania również są obsługiwane (jeden starszy identyfikator na partię API i starsza karta co czwartą porcję malowania). Zachowano limit 18 identyfikatorów, pojedyncze zapytanie, 8 kart / sprawdzany między kartami budżet 6 ms, kontrolę montowania, identyfikatora oraz konta. Nie przerywamy aktywnego żądania tylko z powodu zmiany widoku. Bez IntersectionObserver kolejka działa w kolejności zgłoszeń.
- Na rozpoznanym ekranie `#/mixed` z `#mixed[data-title*="anime" i]` natywny licznik Series/Season jest ukrywany już podczas oczekiwania na metadane. Nie zmieniono liczników filmów, kolekcji i folderów; w razie błędu lub braku metadanych przywracany jest natywny mechanizm (dotychczasowe reguły gotowych nakładek pozostają bez zmian). Jeśli instalacja nie udostępnia takiego atrybutu tytułu, wcześniejsze ukrycie nie zadziała, a stosowana jest dotychczasowa reguła.
- Wspólny renderer łapek używa `svg + use` wskazującego na oryginalne cztery elipsy i ścieżkę, współdzielone raz na dokument. Zamiast 6 węzłów na ikonę są 2, plus jedna współdzielona definicja (8 węzłów). Zachowano kształt, kolory, viewBox, klasy, pozycje i dotychczasowy kod awaryjny bez dokumentu. Jest to kompozycja wektorowa ikony, nie całego kafelka. Na stronie HTTP odnośnik rozwiązywany jest względem rzeczywistego URL dokumentu, a nie potencjalnie odmiennego base URL.

## Testy
- 615 testów Python i 128 skryptów Node.js, `tools/run_tests.py`: PASS.
- Chromium (`tools/test_priorities_248_browser.py`): 80 ciepłych i 80 zimnych kart, zmiana priorytetu po skoku w obie strony, rezerwacja najstarszego zadania, zwalnianie obserwacji, odpowiedź 403 i zmiana konta, ukrycie licznika i przypadki awaryjne. Porównanie rasteryzacji 20 ikon (5 rozmiarów 12–96 px, 4 kolory) z wersją 0.4.247, DPR 1/1.25/2: 0 różniących się pikseli.
- Dotychczasowy test kolejki (100 kart, współdzielenie zapytań, izolacja kont), wspólne znaczniki Home/native/preview na czterech rozmiarach okna, 711 kart i przyciski informacji, oba rodzaje popoutów po 300 kart na czterech rozmiarach ekranu: PASS.
- Ograniczenia: brak SDK .NET 10; brak działającego serwera Jellyfin; polityka Chromium blokuje nawigację HTTP (`ERR_BLOCKED_BY_ADMINISTRATOR`), więc niezweryfikowano zachowania odnośnika SVG na rzeczywistym URL HTTP z base href. Wszystkie testy przeglądarkowe są syntetyczne. Nie deklarujemy procentowej poprawy wydajności rzeczywistej biblioteki.

## Zakres
Nie włączono eksperymentalnego pełnego renderera bitmapowego, trwałego cache danych i grafik ani wirtualizacji. Nadal istnieją natywne karty Jellyfina. Nie zastępujemy funkcji Jellyfina bez potwierdzenia ich zgodności. Priorytety oraz kompaktowe łapki zmniejszają oczekiwanie/pracę, ale nie są pełnym przejęciem bibliotek.
