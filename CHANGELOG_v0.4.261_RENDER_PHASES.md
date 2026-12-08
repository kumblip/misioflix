# MisioFlix 0.4.261.0 — fazy renderowania

Aktualizacja przyrostowa z 0.4.260.0. Bez zmian CSS, jakości obrazów,
logiki rund, API personalizacji lub sposobu zapisu preferencji.

## Produkcja

1. Wspólna kolejka faz odczytu i zapisu `MisioFlixFrameBatch` (Home,
   pozycjonowanie natywnych przycisków informacji i kontrolka Do góry).
   Odczyty współpracujących modułów poprzedzają ich zapisy. Bez globalnego
   przechwytywania DOM. Korekta kotwicy przewijania może nadal wymagać
   pomiaru po aktualizacji. Pozostałe moduły nie są automatycznie objęte.
2. Własne biblioteki i wirtualne popouty: odczyt geometrii przed zapisem,
   brak ponownego odczytu położenia siatki w zwykłym przewijaniu; osobne
   pomiary faz, przyrostowe mierzenie zmienionych rzędów i przeliczanie
   sum wysokości od pierwszej zmiany. Przy niezmienionym zakresie odczyt
   partii kart aktualizuje tylko dotknięte rzędy. Pełny przebieg pozostaje
   przy zmianie geometrii, zakresu i personalizacji.
3. Client: odczyt geometrii kontrolki Do góry poza zdarzeniem scroll,
   pozycjonowanie przycisków informacji w następnej fazie odczytu,
   pojedyncza kontrola widoczności odtwarzacza podczas decorate, pomijanie
   zmian w kontrolowanym obszarze własnej biblioteki. Natywne widoki i
   przejście do odtwarzacza nadal korzystają z właściwego renderera.
4. Zimne / odległe okno: puste dodatkowe rzędy nie są montowane zanim
   nadejdą ich dane. Widoczny zakres nie jest ograniczany; zachowany
   pełny zakres planowania danych (minimum trzy rzędy z obu stron) i
   docelowa geometria scrolla. Placeholder może nadal być konieczny
   w obrębie widocznego okna.
5. MAL: identyczny tekst/tytuł przycisku MAL nie generuje własnych
   mutacji. Pomijane są znane, nieistotne dekoracje. Nadal istnieją
   pełne aktualizacje w razie zmian danych, widoku lub tożsamości.
6. Diagnostyka: `frameBatch`, `windowWork.readMs`, `commitMs`,
   `readCount`, `commitCount`, `anchorReads`, `measuredRows`,
   `skippedRows`, `skippedSlots`, `unchangedSlots`, `slotWrites`,
   `priorityPages`, `placeholderSlotsDeferred` (suma odroczonych slotów
   w kolejnych próbach, nie liczba unikalnych kart), `malPaint.ignoredDecoration`.
   `own-library.readWindow` / `commitWindow` oraz odpowiedniki `listing`
   i łączny `renderWindow` (suma faz, bez czasu innych zadań w kolejce).
   Liczniki zachowane w segmentach raportu. Porównując renderWindow z 260,
   uwzględnić zmianę pomiaru czasu przy wspólnej kolejce.

## Laboratorium (nieaktywne w produkcji)

Warstwa statyczna plakatu, Worker, niezależny cache Blob z autoryzacją i
rewizją. Weryfikacja rzeczywistego IndexedDB zablokowana przez politykę
środowiska przeglądarki. Brak gwarancji zgodności pikselowej i hosta
produkcyjnego; istniejący renderer HTML/SVG pozostaje aktywny. Można pominąć
cały katalog experiments przy instalacji, tak jak w 260.

## Weryfikacja

648 testów Python, 142 skrypty Node. Testy Chromium z symulowanym API:
pełny start, pięć powierzchni, cztery klasy widoku, szablon i zmiana
orientacji, natywne przyciski 711 kart, bufor obu stron przy 25/150/750 ms,
przyrostowe dekoracje, diagnostyka i izolacja kont. Porównanie kontrolowane
pierwszego odczytu: 24 -> 12 placeholderów, wysokość siatki 39012.5 px
w obu wersjach; po odczycie 24 karty w obu. Laboratorium: 20 kontekstów,
rzeczywisty Worker i syntetyczny plakat, symulowany dysk; bez ponownego
odczytu źródła na trafieniu, zmiana rewizji, odmowa dostępu i czyszczenie.
Brak SDK .NET 10 i testów na żywym NAS-ie. Nie jest to dowód spadku
`forcedLayoutMs` na rzeczywistym sprzęcie.
