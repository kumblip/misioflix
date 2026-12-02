# MisioFlix 0.4.183.0 — Ostatnio oglądane w karuzelach gatunkowych

Poprawka na 0.4.182.0. Nadpisać pliki w katalogu głównym projektu i uruchomić build. Nie usuwać ani nie resetować bazy.

- Każda karuzela gatunkowa ma własny przycisk Ostatnio oglądane obok Ostatnio dodane.
- Tryb korzysta ze wspólnego, uwierzytelnionego indeksu faktycznego odtwarzania 182, bez importowania dat MAL i bez skanowania odcinków. Pierwsze użycie może pobrać indeks; kolejne karuzele korzystają z pamięci.
- Przecięcie indeksu z istniejącą pulą karuzeli respektuje konfigurację gatunków AND/OR, zakres bibliotek oraz bieżące filtry osobiste. Chronologia od najnowszego odtworzenia. Produkcja może wystąpić w kilku karuzelach.
- Pełna lista po kliknięciu nazwy gatunku zachowuje tryb i chronologię. Karty historii korzystają z istniejących danych ramek i liczników.
- Pusta historia nie ukrywa przełączników karuzeli; można wrócić do pozostałych trybów. Zmiana trybu dotyczy tylko danej karuzeli.
- Bez zmian w backendzie, historii i synchronizacji MAL. Zmienione metadane wersji.

Testy lokalne: 563/563 Python (tests/current), 81/81 skryptów Node.js (tests/current), node --check home.js. Nowy test sprawdza wspólny indeks, chronologię, niezależne karuzele, stronicowanie, zmianę filtrów, pustą historię i powrót do innych trybów. Kompilacja .NET, wizualny test przeglądarkowy i test NAS nie zostały wykonane.
