# 0.4.161.0 — Play w szczegółach i całe kafelki Oglądaj dalej

Baza: 0.4.160.0 (potwierdzone przez użytkownika działanie natywnego Play na stronie głównej).

- Oglądaj dalej: plakat, tytuł, pasek postępu i pozostała powierzchnia karty wywołują ten sam widoczny natywny przycisk Resume z 160. Enter/Spacja na karcie również działają. Informacje, ukrywanie, przywracanie, usuwanie i pozostałe kontrolki są wyłączone z tej akcji. Przeciąganie karuzeli nadal tłumi kliknięcie.
- Szczegóły (sezony, więcej podobnych i inne karty mediów): istniejący natywny przycisk Play/Resume pozostaje tym samym elementem, w prawym dolnym rogu plakatu. Jeśli brakuje go w prawidłowo zainicjalizowanym emby-itemscontainer, dodajemy akcję Resume z metadanymi nadrzędnej karty. Brak duplikatów, kolekcje i foldery nie otrzymują przycisku. Na innych typach kontenerów nie tworzymy niezweryfikowanych akcji.
- Gatunki: rezerwacja szerokości przycisku i dodatkowych 4 px. Pozostałe przyciski natywne nadal pojawiają się przy najechaniu/fokusie.
- Bez zmian w API, MAL/SIMKL, NFO, katalogach, ustawieniach i jakości plakatów. Brak automatycznego przekierowania do szczegółów z akcji Resume.

Testy: 624 Python i 84 skrypty Node.js PASS. Nowe scenariusze obejmują pełny kafelek Resume, klawiaturę, niezależne akcje pomocnicze oraz dekorowanie istniejącego i tworzenie brakującego natywnego przycisku w szczegółach. Test Chromium przekroczył limit czasu; nie potwierdzono układu w rzeczywistym kliencie. Brak SDK .NET i testu na NAS-ie.

Instalacja: nałożyć komplet plików ZIP na działającą wersję 0.4.160.0, uruchomić standardowe build/release i odświeżyć klienta.
