# 0.4.191.0 – kompaktowe wyszukiwarki

- Dwa niezależne przyciski i okna wyszukiwania, bez zmiany źródeł katalogu.
- Pasek tytułu, przełączniki „Pokaż/Ukryj zaawansowane” (domyślnie ukryte) i „Pokaż/Ukryj gatunki” (domyślnie widoczne). Ukrycie nie resetuje filtrów.
- Zakres lat od–do dla anime i filmów/seriali. Dla anime oddzielne pola rok i pora roku emisji; w widoku indywidualnych sezonów filtr dotyczy metadanych danego sezonu, a nie numeru sezonu.
- NFO: tagi typu `Lato 2017`, jawny sezon lub data premiery. Uzupełnienie brakującej daty z istniejącego lokalnego archiwum MAL (`node.start_date`, nigdy osobiste `list_status.start_date`). Nie ma nowych żądań internetowych. Nieznany sezon nie jest zgadywany.
- Jednorazowe odświeżenie cache katalogu (nowy schemat), późniejsze filtry działają na pobranych danych. Historia i backupy pozostają bez zmian.
- Weryfikacja: 578 testów Python, 86 skryptów Node; kontrola układu i przełączników na testowym DOM w Chromium 320/390/1280 px. Brak SDK .NET i rzeczywistego Jellyfin do sprawdzenia kompilacji i integracji.
