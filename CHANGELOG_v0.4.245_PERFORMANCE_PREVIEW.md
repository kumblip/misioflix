# 0.4.245.0 — wersja robocza (niepełny etap 1)

Baza: 0.4.244.0. Nadpisać pliki w kopii repozytorium, nie w katalogu DLL.

- Wielokartowa diagnostyka za pomocą BroadcastChannel, ograniczenie liczby raportów kart, informacja o brakujących raportach końcowych.
- Cache stron natywnej biblioteki w RAM (15 sekund od odpowiedzi, maksymalnie 24 wpisy); współdzielenie zapytań w toku; rozdzielenie według serwera, użytkownika i sesji uwierzytelnienia.
- Pobranie następnej strony po przerwie w aktywności, odroczenie skanowania lokalnego statusu podczas przewijania.
- Telemetria istniejącego cache katalogów Home.

Testy: 615 Python, 128 skryptów Node.js; test pojedynczej karty Chromium z symulowanym API zaliczony. Test wielokartowy Chromium zablokowany przy nawigacji (ERR_BLOCKED_BY_ADMINISTRATOR). Nie wykonano kompilacji .NET 10 ani pomiarów na rzeczywistej bibliotece Anime PL.

Braki: trwały cache natywnej biblioteki, synchronizacja przyrostowa, optymalizacja serwera, wirtualizacja i wspólny silnik renderowania. Nie jest to ukończone wydanie Data Engine. Nie publikować jako stabilnej wersji.
