# MisioFlix 0.4.234.0 — etap 6: karuzele, sortowanie i przewijanie

- Biblioteki, propozycje gatunkowe i własne karuzele korzystają z jednego generatora kontenera nagłówka, przycisków sortowania, strzałek i kontenera kafelków w `home.js`.
- Jeden mechanizm synchronizacji aktywnego trybu (także `aria-pressed`) i blokady sortowania na czas ładowania, w tym listy wyboru sortowania własnej karuzeli.
- Wspólna obsługa strzałek, przeciągania myszą i rysikiem oraz doładowania przy końcu karuzeli. Przewijanie dotykowe pozostaje natywne; bez zmiany progów i długości kroku. Kompaktowe karuzele Oglądaj dalej i Do obejrzenia zachowują własne układy i kroki.
- Nie zmieniono źródeł danych, filtrów, sortowania danych, limitów stron (10/25, losowanie biblioteki 5), przypięcia, szablonów, CSS i logiki odtwarzania. Kolekcje nie dostają sortowania historii ani Dokończ. Zachowano odrębne adaptery API i listy uprawnionych pozycji.
- Testy: 615 Python, 121 Node.js oraz Chromium 390×844, 844×390, 768×1024, 1900×900. Przeglądarkowy test wykorzystuje wspólne rzeczywiste funkcje UI, symulowane źródła kolejnych stron i testowe karty. Zaktualizowano asercje statyczne dotyczące przeniesionego kodu oraz konteksty izolowanych testów Node, bez usuwania testów. Nie wykonano kompilacji .NET ani testu na serwerze Jellyfin.
