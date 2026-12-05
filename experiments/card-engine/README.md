# MisioFlix — Card Engine, roboczy etap 0.4.247.0

Baza: pełne 0.4.244.0 + aktualizacje 0.4.245.0-preview i 0.4.246.0.
To kod do dalszej integracji, nie gotowe wydanie. Numer meta.json pozostaje 0.4.246.0. Nie publikować jako stabilnej wersji.

## Zmiana produkcyjna
`src/Jellyfin.Plugin.MisioFlix/Web/client.js`: trafienia w metadataCache oraz wyniki pobierania metadanych przekazywane są do kolejki malowania; wywołanie queueMetadata nie przebudowuje od razu DOM. Kolejka scala zgłoszenia tej samej karty, sprawdza aktualny identyfikator i konto, przerywa pracę po maksymalnie 8 pozycjach lub po przekroczeniu budżetu 6 ms między pozycjami. Budżet nie ogranicza pojedynczego wywołania useMetadata, które nadal może być kosztowne. Mechanizmy istniejących kart pozostają aktywne.

## Eksperyment (nie ładowany przez wtyczkę)
- `card-engine.mjs`: kompozycja poleceń rysowania w jedną bitmapę PNG; rzeczywiste przyciski stref akcji, ograniczony cache Blob w RAM, klucze uwzględniające konto, wersje danych i układu, DPR; wirtualna siatka z buforem i dwoma równoległymi zadaniami.
- `worker.mjs`: punkt wejścia Web Worker (OffscreenCanvas). Nie testowano jeszcze uruchomienia Workera w rzeczywistym Jellyfinie; host musi obsłużyć generacje konta, anulowanie, CSP i dostarczanie obrazów.
- Brak adaptera dokładnego wyglądu MisioFlixa, brak mapy wszystkich rzeczywistych akcji, brak przejęcia React/routera, brak trwałego cache IndexedDB i synchronizacji przyrostowej. Klucze cache wymagają rzeczywistej wersji danych; nie wolno używać tokenów jako scope. Przy zmianie konta host musi wyczyścić cache i zamknąć siatkę. Nie podłączono modułu do żadnej z pięciu powierzchni.
- Prototyp nie jest alternatywą dla działającego interfejsu. Nie usuwa natywnych kart Jellyfin.

## Testy
Z katalogu repozytorium:
```
node experiments/card-engine/test.mjs
python experiments/card-engine/browser-test.py
python tools/run_tests.py
```
Test Chromium wymaga Playwright i Chromium. Testy są syntetyczne. Sprawdzono rzeczywistą bitmapę, kliknięcie, usunięcie zasobów, wirtualną siatkę 10 000 modeli (25–35 widocznych/zbuforowanych kart) oraz 100 kart produkcyjnej kolejki metadanych z duplikatami i zmianą konta. Wcześniejszy pełny zestaw regresji po zmianie client.js przeszedł: 615 Python, 128 skryptów Node. Nie skompilowano .NET 10 i nie testowano na prawdziwym serwerze.
