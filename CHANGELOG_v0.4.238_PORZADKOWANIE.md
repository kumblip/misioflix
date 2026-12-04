# MisioFlix 0.4.238.0 – etap 10: porządkowanie historycznego kodu

Baza: 0.4.237.0. Zmiany zachowawcze, bez zmiany formatu danych, API, historii, szablonów, filtrów i zachowania odtwarzania.

- Usunięto stare reguły rysowania ramek Home: obrysy prostych statusów, wcześniejszą warstwę `::before`, powtórzone selektory rund i pauzy MAL oraz obrys aktualizacji na plakacie ze starych bloków. Wspólny kompozytor z etapu 1 nadal rysuje wszystkie te stany i niezależny obrys aktualizacji.
- Usunięto stary renderer mieszanej ramki MAL dla Home z `mal-frames.css`. Pozostawiono reguły natywnych kart, szczegółów i odcinków jako zabezpieczenie dotychczasowych wariantów. Arkusz nadal obsługuje również elementy niezwiązane z ramkami plakatów.
- Usunięto powtórzony blok palety neutralnych przełączników języka. Pozostałe wartości i położenia przełączników nie zostały zmienione.
- Usunięto cztery nieużywane funkcje językowe w `home.js`; testy sprawdzają tę samą interpretację bezpośrednio we wspólnym `catalog-rules.js`. Dostosowano testy statyczne sprawdzające stare selektory oraz granice fragmentów JS. Nie usunięto testów.
- Weryfikacja: 615 testów Python, 124 skrypty Node.js; Chromium: ramki czterech widoków z/bez arkusza MAL, wszystkie pięć kategorii podglądu oraz reguły katalogu i odrębne listy gatunków. Bez kompilacji .NET i bez testu z rzeczywistym serwerem.
- Etap 10 zakończony w zakresie bezpiecznie zweryfikowanych usunięć. Nie jest to całkowite usunięcie historycznych adapterów ani audyt każdej reguły CSS w rzeczywistym Jellyfinie.

## Kolejka poprawek po przebudowie (bez implementacji w 238)

1. Dynamiczne liczniki gatunków w wyszukiwarkach anime i filmów/seriali: przeliczać po każdej zmianie filtrów, uwzględniając kombinacje wymaganych gatunków i wykluczeń oraz wszystkie pozostałe warunki (audio/lektor, napisy, status, itd.). Zachować rozdzielone katalogi. Ustalić prezentację licznika dla samego wykluczonego gatunku.
2. Wyjaśnić zielony znacznik z ptaszkiem na niektórych natywnych kartach biblioteki (zrzut Filmów ENG). Nie usuwać znacznika bez ustalenia jego źródła i znaczenia.
3. Zdiagnozować przycinanie podczas doładowywania dużej biblioteki Anime PL mimo mocnego komputera i połączenia LAN. Zmierzyć koszty DOM, obserwatorów, renderowania oraz zapytań przed wyborem optymalizacji.
4. Skorygować skalowanie przycisków sortowania i strzałek w podglądzie personalizacji względem rzeczywistego widoku.
5. Uporządkować czytelność panelu Moje karuzele i mechanizm zatwierdzania/zamykania niezapisanych zmian.
