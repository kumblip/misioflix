# MisioFlix 0.4.281.0 — optymalizacja zimnego startu 8a.1

- Zapis United dzieli metadane i relacje w jednym drzewie JSON; przygotowane polecenia SQLite są współdzielone w ramach transakcji.
- Nowe pomiary rozbijają pełną projekcję na fazy, bez rejestrowania danych użytkownika.
- Bez zmian schematu, trwałości transakcji, kontroli dostępu i integracji MAL. Cel 2 sekund wymaga osobnego potwierdzenia na rzeczywistym katalogu.
