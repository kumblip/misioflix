# MisioFlix 0.4.254.0 — odporność startu i współdzielone metadane

Aktualizacja przyrostowa z 0.4.253.0. Nie wymaga resetowania danych ani ustawień.

## 1. Start
- Home rejestruje obsługę cyklu życia przed pierwszą próbą montażu. Istniejący heartbeat wykrywa brak korzenia Home, późną sesję i brak zależności także bez mutacji DOM.
- Przy synchronicznym błędzie montowania: usuń niedokończony widok i markery CSS, maksymalnie trzy próby dla bieżącej trasy/sesji; następnie pozostaw widok natywny. Nie dodano automatycznego przeładowywania dokumentu. Istniejący osobny mechanizm naprawy natywnego /mixed nie zmienia się.
- Pierwsze dekorowanie natywnych kart nie blokuje rejestracji dalszych nasłuchów. Ograniczone próby po opóźnieniu zależności.

## 2. Wczesna diagnostyka
- Gdy WebDiagnosticsEnabled, niewielki startup.js ładuje się przed modułami defer. Rejestruje nazwy własnych zasobów, fazy, czasy i ograniczone do własnych plików błędy zasobów/skryptów i odrzuconych obietnic z rozpoznawalnym stosem. Limit 64 zdarzeń w pamięci bieżącego dokumentu, bez URL-i, tokenów, treści błędów, zapisu do storage i wysyłki do serwera.
- Raporty zawierają startup i metadata. Awaryjne ładowanie diagnostyki z panelu nie używa już numeru 0.4.245.0; preferuje bieżący URL zasobu. Jeśli sam startup.js nie zostanie pobrany, nie może zarejestrować własnej awarii. Jest to dodatkowe małe synchroniczne żądanie przy zimnym starcie, wersjonowane tak jak pozostałe zasoby.
- Awaryjny odczyt w konsoli: `window.MisioFlixStartup?.snapshot()`.

## 3. Wspólna warstwa metadanych
- Pula identycznych pól opisowych po aktualnej autoryzowanej odpowiedzi z /home/shelf, /home/recommendation-cards i /home/library-cards; obejmuje renderer pięciu głównych powierzchni. Zakres server/user/session, limit 1152 pozycji i 4 MiB szacowanej zawartości (nie całkowitej sterty JS), TTL 45 s od ostatniego użycia, usuwanie przeterminowanych pozycji przy kolejnym zapisie/odczycie diagnostycznym. Gatunki są niemutowalne i ich normalizacje są współdzielone przez WeakMap. Nie wykorzystuje starych pól uprawnień, ocen, oglądania, kolekcji lub pozycji odtwarzania.
- Identyczne równoległe odczyty /home/recommendation-watch-status bez odrębnego sygnału anulowania współdzielą jedno zapytanie. Wynik nie jest zachowywany po jego zakończeniu. Zmiana sesji odrzuca odpowiedź z poprzedniej sesji. Zmiany uprawnień i indeksu czyszczą pulę; odczyty statusu przestają być łączone po lokalnych zmianach oglądania/ocen. Pozostałe warunki autoryzacji oraz dotychczasowe cache pozostają.
- Brak omijania /home/library-cards; pula statycznych pól nie oszczędza ich transferu, bo wymaga świeżej odpowiedzi. Jest podstawą dalszej pracy, nie pełnym wspólnym trwałym cache. Brak zmian jakości obrazów, CSS i renderera HTML/SVG.

## Weryfikacja
- 618 testów Python, 132 skrypty Node. Testy Chromium z symulowanym API: pełny start modułów, późna sesja bez mutacji DOM, późny host/zależności, przejście z natywnej biblioteki, awaria jednorazowa i trwała, własne biblioteki 1–50 tys., oba rodzaje popoutów i karuzel. Brak kompilacji .NET 10 i testu z rzeczywistym serwerem Jellyfin. Nie ustalono jednoznacznej przyczyny wcześniejszego chwilowego problemu na NAS-ie; nie gwarantuje naprawy wszystkich awarii. Brak benchmarku rzeczywistej redukcji RAM/CPU/transferu.
