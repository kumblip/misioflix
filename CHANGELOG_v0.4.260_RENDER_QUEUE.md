# MisioFlix 0.4.260.0

Baza: 0.4.259.0, paczka `misioflix-0.4.259.0-dekoracje-wznowienia-karuzele-update.zip`. Aktualizacja przyrostowa, nie pełne źródła. Nie zmienia CSS ani jakości obrazów; zachowuje dotychczasowe moduły personalizacji. Ustawienia nadal są zapisane przez istniejące API profilu Jellyfin; nie zmienia się tu ich przypisania do fizycznego urządzenia.

## Zmiany produkcyjne
1. Kolejka pionowych wirtualizowanych bibliotek i popoutów: widoczne karty pierwsze; odroczenie odczytu wyłącznie buforowych kart przy ruchu, krótka maksymalnie 90 ms tolerancja dla bliskiego odczytu z mierzoną latencją do 250 ms, jeśli jest bliski typowemu zakończeniu. Dalsze skoki nadal anulują zbędny odczyt. Trzy rzędy danych na obie strony i jedna logiczna aktywna partia po 24 pozostają. Brak gwarancji konkretnego spadku anulowań; opóźnienie buforowej pracy jest celowe i może opóźnić przygotowanie sąsiednich kart.
2. `renderWindow`: wykorzystanie wymiarów border-box z ResizeObserver (sprawdzenie szerokości, usuwanie przy zmianie geometrii/personalizacji/odmontowaniu), fallback do odczytu DOM; mniej identycznych zapisów spacerów i powtórzonych odczytów położenia. Brak zmiany estetyki.
3. `client.decorate`: pominięcie pełnego przebiegu, gdy mutacje ograniczają się do własnych siatek/karuzel i aktualna jest sesja; nie dotyczy zmian widoku, natywnych kart, odtwarzacza, nowych struktur. Nie jest pełną przyrostową obsługą dowolnego natywnego DOM.
4. MAL: nie powtarza malowania po odczycie wznowień, jeśli zbiór aktywnych produkcji/sezonów/odcinków nie zmienił się; ignorowanie zmian w konkretnych elementach dekoracyjnych i statusie biblioteki. Zmiany danych i niejednoznaczne mutacje nadal powodują pełne sprawdzanie.
11. Zapis liczników w każdym zachowanym segmencie diagnostycznym wraz z `counterDocumentId` i `counterSemantics: document-cumulative`. Liczniki są kumulatywne od powstania dokumentu, także przed rozpoczęciem sesji. Przy przerwie w tym samym dokumencie nie sumować powtórzonych wartości; nie wszystkie liczniki mają identyczne zasady unieważniania. Raport zachowuje limit segmentów i rozmiaru. `windowWork` (canceled = anulowania podczas harmonogramowania, scopeCanceled = reset/dispose), `clientScan`, `malPaint`.
12. Atrybucja skryptów w Long Animation Frames: nazwy z zamkniętego zestawu modułów i czas skryptu, dostępny czas wymuszonych stylów/układu. Brak pełnych URL, zapytań lub treści skryptu. Nie identyfikuje wszystkich długich zadań, brak danych w nieobsługiwanych przeglądarkach lub dla nieznanych skryptów.

## Punkty 5–7 – eksperyment, nie wdrożenie produkcyjne
Rozszerzony kod pod `experiments/card-engine/`: kompozytor, Worker, trwały cache, nowy adapter ustawień i audyt wizualny. Wszystkie 20 porównań wykazało różnice, nie zastąpiono HTML. Prawdziwy origin IndexedDB/modułowego Workera niedostępny w środowisku testowym. Zob. README eksperymentu.

## Ograniczenia
Brak .NET 10 SDK w środowisku, nie skompilowano DLL. Testy Chromium z symulowanym API. Brak pomiaru rzeczywistego spadku liczby anulowanych żądań lub przyspieszenia na NAS-ie. Eksperymentalne grafiki nie są renderowane w produkcji. Nie zmieniano formatu zapisu personalizacji.
