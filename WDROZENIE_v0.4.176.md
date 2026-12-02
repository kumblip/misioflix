# Instalacja samej poprawki 175 → 176

1. Zabezpiecz repozytorium i aktualną DLL wersji 175. Przed instalacją na serwerze wykonaj kopię całego katalogu danych MisioFlix, zwłaszcza `misioflix/watch-history.json`, `.bak` i `watch-history-backups/`. Nie usuwaj historii.
2. Rozpakuj ZIP poprawki bezpośrednio do głównego katalogu źródeł 0.4.175.0, nadpisując istniejące pliki. To nie jest pakiet instalacyjny DLL. Nie trzeba usuwać żadnych plików. Nie nakładaj na 173 bez poprzedniej poprawki 173→175.
3. Prześlij zmiany do repozytorium i uruchom GitHub Actions — build dla Jellyfin 12.4. Sprawdź testy, harness historii i kompilację DLL. Manifest publikacji uzupełni istniejący workflow po zbudowaniu pakietu; nie wpisujemy fikcyjnej sumy kontrolnej.
4. Zainstaluj wynik kompilacji według dotychczasowej procedury i zrestartuj Jellyfin. Odśwież przeglądarkę (Ctrl+F5). Sprawdź wersję 0.4.176.0.
5. Otwórz Hellsing Ultimate. Jeżeli baza 175 przechowuje zdarzenie ukończenia E10 w aktualnej, niedomkniętej rundzie i nie było późniejszego ręcznego odznaczenia, naprawa powinna automatycznie rozliczyć tę rundę (liczniki 2×, zielone podstawowe ramki, fiolet MAL może pozostać). Nie odtwarzaj ponownie odcinka przed sprawdzeniem stanu, aby niepotrzebnie nie rozpocząć nowej rundy.
6. Na innym tytule testowym sprawdź stan tuż przed 80% finału i po osiągnięciu 80%, także przy pominięciu wcześniejszych odcinków, potem restart i odczyt na innym urządzeniu. Sprawdź sezon, pojedynczy odcinek, powiązane miniatury, niezależność MAL i półkę kontynuowania.
7. W przypadku regresji zachowaj kopię nowych danych i przywróć poprzednią DLL. Jeżeli chcesz cofnąć również jednorazowe rozliczenie rundy, przywróć kopię danych wykonaną przed aktualizacją. Nie cofaj samych liczników ręczną edycją bez kopii.
