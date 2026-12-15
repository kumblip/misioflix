# MisioFlix 0.4.281.0 — optymalizacja zimnego startu 8a.1

- Zapis United dzieli metadane i relacje w jednym drzewie JSON; przygotowane polecenia SQLite są współdzielone w ramach transakcji.
- Nowe pomiary rozbijają pełną projekcję na fazy, bez rejestrowania danych użytkownika.
- Bez zmian schematu, trwałości transakcji, kontroli dostępu i integracji MAL. Cel 2 sekund wymaga osobnego potwierdzenia na rzeczywistym katalogu.

- 8a.2: pełna projekcja ponownie używa wcześniej odczytanych obiektów Jellyfin do faktów, historii i lokalnych dekoracji (wyłącznie w bieżącym żądaniu, przy aktywnej zgodnej generacji). Końcowe kontrole pozostają na żywo. Pierwsze strony maksymalnie trzech bibliotek pobierane są równolegle; przetwarzanie dowodów i dalsza paginacja pozostają sekwencyjne.
