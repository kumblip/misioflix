# MisioFlix 0.4.230.0 — etap 2: wspólne oznaczenia

Aktualizacja przyrostowa z 0.4.229.0. Nowy zasób `Web/marks.js` jest ładowany przed `client.js` przy włączonej skórce.

- Jeden generator SVG łapek, poprawna zamknięta ścieżka z dotychczasowej łapki MAL, wspólne kolory (sezony #f7b449, odcinki #6bd1f6, numer sezonu #ff606b, ocena #ee9fc9). Home, natywne biblioteki, MAL, legenda i podgląd używają tej samej geometrii.
- Jeden generator wierszy liczników, aktualizacji oceny, kolekcji oraz oznaczeń rodzaju i roku. Adapters zachowują klasy CSS i dane źródłowe. Natywne formatowanie liczby zero i przecinka zachowano dla zgodności.
- Jeden generator flag i ich kontenera dla danych rzeczywistych i podglądu; zachowane PL/ENG i kształty audio/napisy/oba, unikalne identyfikatory SVG, izolacja przykładowych flag przed odświeżaniem indeksu.
- Pusty kontener liczników nie zostawia obramowania po ukryciu ostatniego oznaczenia.
- Bez zmian w serwerowym modelu ustawień, historii, ocenach, filtrowaniu gatunków, odtwarzaniu lub mechanizmie ramek. Nie zmieniano celowych wariantów pozycjonowania i wielkości. Natywna struktura kart i starsze reguły CSS pozostają do kolejnych etapów.

Weryfikacja: 615 testów Python, 118 skryptów Node.js; Chromium 4 widoki (realne renderery w fixture z testowym API); regresja ramek 229 w 4 widokach z/bez CSS MAL. Nie wykonano kompilacji .NET ani testu na produkcyjnym Jellyfinie.
