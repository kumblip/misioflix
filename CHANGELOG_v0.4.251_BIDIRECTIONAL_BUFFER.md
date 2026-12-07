# 0.4.251.0 — zbiorcza aktualizacja z 0.4.250.0

Instalacja bezpośrednio na 0.4.250.0. Zastępuje wcześniejszą paczkę roboczą
0.4.251.0 i zawiera wszystkie jej poprawki. Nie należy instalować obu paczek.

## Stabilizacja siatki i flag
- Wirtualna siatka kalibruje szacunkową wysokość nieodwiedzonych rzędów na podstawie mediany pierwszych kompletnych, zmierzonych rzędów. Rzeczywiste wysokości poszczególnych rzędów i mechanizm utrzymania kotwicy przewijania pozostają zachowane. Geometria kolumn jest używana ponownie do czasu zmiany szerokości, rozmiaru okna lub personalizacji.
- Flagi językowe: do 12 ID na zapytanie (poprzednio 6), zgodnie z istniejącym limitem kontrolera i serwisu. Krótkie 20 ms okno scala zgłoszenia. Zmiana indeksu lub konta nadal unieważnia dane; pierwsza odpowiedź indeksu nie resetuje pustego cache bez potrzeby. Własna biblioteka pomija skany po zmianach niezwiązanych z kartami; pozostałe powierzchnie zachowują poprzedni zakres obserwacji.
- Nie zmieniono CSS kart, ich akcji, historii oglądania, schematu API, domyślnego trybu bibliotek ani logiki uprawnień. Nie dodano niezależnego limitu wielkości biblioteki.

## Bufor dwukierunkowy
- Widoczne karty mają pierwszeństwo, następnie dotychczasowe okno DOM.
- Bufor danych obejmuje co najmniej trzy rzędy przed i trzy za aktualnym
  widokiem, w granicach katalogu, po zaspokojeniu żądań pierwszoplanowych.
  Jest to docelowy zakres przygotowania, nie gwarancja natychmiastowej dostępności.
- Na szybkim połączeniu dodatkowo dwa rzędy w kierunku ruchu (trzy podczas
  szybkiego przewijania); po częstej zmianie kierunku dodatkowy zakres z obu
  stron. Najbliższe brakujące strony wygrywają, kierunek rozstrzyga remis.
- Po odpowiedziach trwających średnio ponad 600 ms (średnia wykładnicza) lub
  aktywnym saveData dodatkowy zakres jest wyłączany, bazowy pozostaje. Czas
  odpowiedzi obejmuje też pracę serwera i klienta, nie jest pomiarem RTT.
  Zwłoka spekulacyjna zależnie od warunków: 120/400 ms i 100/350 ms ciszy
  przewijania. Jeden aktywny fetch kart, do 24 ID na żądanie; odległe żądanie
  można anulować, by obsłużyć nowy widok. Nie rozpoznajemy rodzaju sieci.
- Bez powiększania okna DOM ani zmiany jakości grafiki. Dane opuszczające
  ekran pozostają w istniejącym ograniczonym cache RAM (do 1152 DTO, 120 s
  ważności; usuwanie najdawniej używanych poza aktualnym oknem). Brak nowego
  trwałego cache lub dodatkowych bitmap w tym wydaniu. Brak zmian CSS kart.

## Weryfikacja
- Utrzymywana regresja: 615 testów Python, 128 skryptów Node.
- Chromium: cztery rozmiary ekranu, filtry/sortowanie, rejestr, uprawnienia,
  zmiana konta, powrót i awaria; biblioteki 1000–50000 pozycji, po 24 aktywne
  karty w maksimum trzech próbek skoków (początek/koniec/powrót).
- Test danych obu stron w katalogu 10000 pozycji, symulowane opóźnienia
  odpowiedzi 25/150/750 ms, widoki 1528x682 i 1528x390. Przygotowano wszystkie
  pozycje w widocznym zakresie i trzech rzędach po obu stronach. Pięć szybkich
  zmian pozycji o +/- 0,75 wysokości karty, próbki po 65 ms: bez widocznych
  placeholderów. Maksymalnie jeden równoległy fetch w tych scenariuszach.
- Test flag: 24 karty, 2 żądania po 12, 1 skan początkowy, 0 skanów po pięciu
  nieistotnych mutacjach, kontrola zmiany indeksu. Kalibracja wysokości
  348,53 px vs 348,53 px rzeczywista w teście jednakowych kart.

## Ograniczenia
Nie jest to pełny Adaptive Performance Engine: tylko adaptacja spekulacyjnego
pobierania danych do czasu odpowiedzi i saveData. Nie testowano realnego
łącza, przepustowości, utraty pakietów, zużycia GPU ani całej pamięci procesu.
Brak .NET 10 SDK i rzeczywistego Jellyfin; testy z symulowanym API nie zastępują
wdrożenia. Renderer nadal HTML/SVG; brak osobnego bufora gotowych grafik,
kompozycji bitmapowej, trwałego cache danych i synchronizacji przyrostowej.
Katalog nadal weryfikowany/pobierany przy wejściu. Zachowano uprawnienia i
kontrolę sesji; zmiana parametrów bufora nie zmienia zakresu dostępu.
