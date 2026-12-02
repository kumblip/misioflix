# MisioFlix 0.4.180.0

Poprawka wydajności wyszukiwarek anime, filmów i seriali. Aktualizacja z 0.4.179.0.

- Wyszukiwanie korzysta z indeksu statusu i licznika całej produkcji. Przy osobnym wyszukiwaniu sezonów odczytuje indeks sezonu. Nie pobiera list odcinków ani globalnej listy wznowień.
- Indeks jest zapisywany w `watch-history.json` przy rzeczywistych zmianach historii. Starsze dane uzyskują indeks w pamięci, bez kasowania historii i bez zapisywania pliku przy wyszukiwaniu.
- Dla produkcji bez indeksu używane są dane głównego elementu Jellyfin oraz dostępna lokalna pamięć/archiwum MAL. Wyszukiwarka nie inicjuje importu historii odcinków ani połączeń z MAL.
- Historia jest pobierana raz dla zbioru tytułów w otwartej wyszukiwarce, partiami po maks. 80. Wyniki są pokazywane stopniowo. Zmiana tekstu, gatunku, statusu lub progu obejrzeń nie resetuje tej pamięci. Osobne sezony są doładowywane raz po włączeniu ich widoku. Ponowne otwarcie lub ręczne odświeżenie wyszukiwarki pobiera aktualne dane.
- Ramki wyników korzystają z tej samej pamięci, bez dodatkowych pełnych zapytań historii odcinków. Dane pozostają rozdzielone według użytkownika i serwera.
- Bez zmian w regułach zakończenia rundy, licznikach, danych MAL i historii odtwarzania.

Testy wykonane: 559 Python, 79 skryptów Node.js. Nowy test symuluje 603 produkcje i 100 zmian filtrów: 8 początkowych zapytań i 0 dodatkowych zapytań historii po załadowaniu. Testy C# dodane do istniejącego zestawu watch-rounds, lecz nie uruchomione lokalnie z powodu braku SDK .NET. Rzeczywisty czas na NAS-ie nie został zmierzony.

Instalacja: rozpakować do głównego katalogu źródeł 0.4.179.0 i nadpisać pliki. Przed instalacją zalecana kopia `watch-history.json`. Nie ma potrzeby kasowania istniejącej historii.
