# 0.4.159.0 — poprawiona paczka Play/Resume (baza 157)

- Osobny stale widoczny przycisk ▶ w prawym dolnym rogu plakatu kart filmów, seriali i sezonów w propozycjach, bibliotekach MisioFlixa i wyszukiwarkach. Kolekcje nie mają akcji odtwarzania.
- Plakat i tytuł otwierają szczegóły, a przycisk informacji zachowuje wcześniejsze zachowanie. W Oglądaj dalej ▶ jest na małym plakacie; reszta kafelka otwiera szczegóły pozycji, nie odtwarza.
- Użycie natywnego customized built-in `emby-itemscontainer`, metadanych na nadrzędnym `.card` i rzeczywistego przycisku `itemAction[data-action="resume"]`. Bez syntetycznego kliknięcia i bez wywoływania niepublicznego PlaybackManager.
- Oglądaj dalej przekazuje ID dokładnego filmu/odcinka i zapisane ticks; kolejny odcinek nie otrzymuje starej pozycji. Hydratacja kart Home odczytuje ticks z już dostępnych UserData, bez nowych zapytań. Na czas przekazania odtwarzania nie startuje kolejne rozgrzewanie katalogu. Zabezpieczenie konta, serwera i szybkiego podwójnego kliknięcia.
- Jeżeli klient nie udostępnia zainicjalizowanego natywnego kontenera, osobny ▶ dla filmu/odcinka używa sprawdzonej ścieżki przez szczegóły z 157; dla serialu/sezonu otwiera szczegóły. Po przekazaniu kliknięcia do natywnego kontenera nie uruchamiamy awaryjnie drugiego odtwarzania.
- Etykiety gatunków kończą się 4 px przed obszarem przycisku. Ramki, oceny, flagi, obrazy, liczba pozycji i lekki katalog bez zmian.

Instalacja: nałożyć komplet plików na repozytorium 157 albo 158 (paczka zawiera także przywrócenie details.js i testów zmienionych przez 158). Zastępuje wcześniejszą nieinstalowaną paczkę 159. Nie nakładać wcześniejszego ZIP-a 159 po poprawce.

Testy lokalne: 624 Python, 83 Node. Nowy test symuluje natywny handler; nie testuje faktycznego Jellyfin Web 12.4. Nie zweryfikowano pełnej implementacji handlera upstream, kompilacji .NET ani pracy na NAS; test layoutu Chromium nie ukończył się w limicie. Zatem wydanie testowe, 157 pozostaje STABLE.
