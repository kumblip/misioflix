# MisioFlix 0.4.158.0 — priorytet startu odtwarzania

Baza: działające 0.4.157.0, Jellyfin 12.4, .NET 10.

- „Oglądaj dalej” może użyć już istniejącej, widocznej natywnej akcji Jellyfin na stronie głównej tylko przy zgodności ID filmu/odcinka, serwera, typu, akcji i pozycji wznowienia. Bez tworzenia syntetycznych kontrolek, zgadywania wewnętrznego PlaybackManager, modyfikacji bundla Jellyfin, komend zdalnej sesji, czy bezpośredniego otwierania URL strumienia.
- Jeżeli brak zgodnej akcji, natychmiast używa dotychczasowej ścieżki 140/157 (szczegóły dokładnego `resumeId` i natywne Play/Resume). Ponieważ natywne sekcje Home mogą być wyłączone, jest to ważna i często używana ścieżka. Nie gwarantujemy pominięcia szczegółów na każdym kliencie.
- Podczas przekazywania odtwarzania do natywnego przycisku nie są uruchamiane nowe automatyczne zadania przygotowywania pełnego katalogu; rozpoczęte zapytania nie są anulowane. Dodatkowo odroczone zostaje tworzenie układu i pobieranie metadanych szczegółów przez MisioFlix do zakończenia przekazania i krótkiego okresu ochronnego po kliknięciu (1,2 s). Przy nieudanej próbie układ szczegółów wznawia pracę. Nie opóźniamy natywnego przycisku ani startu odtwarzacza.
- Zabezpieczenie przed podwójnym kliknięciem podczas przekazania i przez 2 s po przekazaniu. Nie ma automatycznej drugiej próby po wysłaniu akcji, gdy nie wiadomo, czy odtwarzacz już startuje. Zmiana kontekstu użytkownika/serwera podczas oczekiwania na przycisk anuluje kliknięcie.
- Bez zmian w plikach serwerowych, CSS, konfiguracji odtwarzacza, jakości, napisach, audio, obsłudze kolejki, historii, MAL/SIMKL, ramach, katalogu, propozycjach oraz workflow. Dotychczasowy mechanizm obsługi sesji i następnego odcinka nie został zastąpiony.

## Weryfikacja i wdrożenie
`python3 tools/sync_version.py`, `node --check` dla home.js i details.js oraz `python3 tools/run_tests.py`: PASS 624 testy Python i 83 skrypty Node.js.
Testy symulują DOM, przekazanie do natywnego odtwarzacza, zgodność pozycji i ID, brak odpowiedniej akcji, podwójne kliknięcia, zmianę użytkownika oraz priorytet nad przygotowaniem katalogu. Nie mierzą czasu pierwszej klatki ani nie potwierdzają zachowania natywnych klientów Android/iOS. Brak .NET SDK oraz dostępu do NAS. Nie deklarujemy konkretnego przyspieszenia ani dostępności szybkiej ścieżki na wszystkich klientach.
Nadpisz pliki ZIP na bazie 157, wykonaj standardowy build/release, restart Jellyfin i odśwież klienta. Porównaj start „Oglądaj dalej” oraz zwykły Play, sprawdź wznowienie, audio/napisy, następny odcinek i powrót z odtwarzacza. W razie regresji wróć do wersji 157. Offline Sync pozostaje odłożony.
