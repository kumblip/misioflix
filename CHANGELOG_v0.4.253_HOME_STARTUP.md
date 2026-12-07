# 0.4.253.0 – naprawa inicjalizacji Home

Aktualizacja przyrostowa na ostatnią zbiorczą 0.4.252.0 (`wspolny-cache-update`).

Przyczyna: connectShelfNavigation uruchamiał shelfWindow także dla obiektów nawigacyjnych Oglądaj dalej i Do obejrzenia, które nie mają row.scroll. shelfWindow próbował wywołać addEventListener na undefined, przerywając montaż Home przed pobraniem danych i rejestracją nawigacji. Błąd odtworzono w Chromium przy uruchomieniu pełnego home.js, bez eksportowania wewnętrznych funkcji.

Naprawa: adapter poziomy jest uruchamiany wyłącznie dla właściwej karuzeli biblioteki lub propozycji, której row.scroll jest bieżącym elementem przewijania. Oglądaj dalej i Do obejrzenia zachowują nawigację bez tego adaptera. Pozostałe optymalizacje i style pozostają bez zmian. Brak migracji danych i ustawień.

Regresja: nowy test tools/test_home_startup_253_browser.py wykonuje rzeczywisty punkt startowy home.js z symulowanym API, sprawdza start z gotową sesją, późną autoryzację, wejście na Home z natywnej biblioteki oraz przejście Home → własna biblioteka → Home. Nie zastępuje testu na rzeczywistym serwerze Jellyfin.
