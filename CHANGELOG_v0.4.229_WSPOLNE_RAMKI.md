# MisioFlix 0.4.229.0 — etap 1: wspólne ramki

- Jeden efektywny kompozytor CSS pełnych ramek plakatów: Home, biblioteki i ich popouty, propozycje i ich popouty, wyszukiwarki z kafelkami Home, natywne karty, główny plakat szczegółów, legenda, podgląd personalizacji.
- Priorytet źródeł: stan rundy > pauza/porzucenie MAL > mieszany status MAL > zwykły status. Brak danych nie wytwarza ramki. Logika źródeł i historia nie zostały zmienione.
- Wspólne kolory, maska i parametry grubości. Bazowo 2 px na kafelkach, 3 px dla głównego plakatu szczegółów i legendy; zachowane promienie powierzchni oraz indywidualne ustawienia kategorii. Skala istniejących szablonów pozostaje zapisana bez migracji.
- Fioletowy obrys MAL niezależny od ramki, nie może zostać wyłączony personalizacją; zakres grubości nadal od 2 px.
- Odcinki w szczegółach zachowują paski na lewej/dolnej krawędzi. Nie zmieniano gatunków, przycisków, odtwarzania ani innych etapów przebudowy.
- Historyczne reguły CSS nadal są w źródłach, ale na obsługiwanych powierzchniach zastępuje je wspólny kompozytor. Usuwanie starego CSS pozostaje odrębnym etapem.
- Weryfikacja: 615 testów Python, 117 skryptów Node; dodatkowy test obliczonych stylów Chromium w 4 widokach, z i bez dodatkowego arkusza MAL. Test opcjonalny: `python tools/test_frames_229_browser.py` (Playwright, Chromium). Nie wykonano kompilacji .NET ani testu na serwerze Jellyfin.
