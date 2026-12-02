# MisioFlix 0.4.187.0 — wersjonowane kopie zapasowe

- Nowy panel administratora „Kopie zapasowe MisioFlix”. Tworzenie, lista, pobieranie, zaplanowanie przywrócenia oraz anulowanie.
- Jeden pełny ZIP na dzień; okno ostatnich 28/29/30/31 dni w zależności od bieżącego miesiąca (według lokalnej daty serwera). Jeden ZIP na miesiąc, sześć miesięcy łącznie z bieżącym. Kontrola co 15 minut, pierwsza po minucie od startu serwera. Brak sztucznych kopii za dni nieaktywności serwera.
- 20 ostatnich różnych przejść między wersjami, np. `przed-0.4.187.0-do-0.4.188.0.zip`. Ponowne zlecenie tego samego przejścia zastępuje jego kopię dopiero po udanej weryfikacji. Kopie ręczne i bezpieczeństwa przy przywracaniu nie są automatycznie usuwane.
- Przed instalacją przyciskiem w ustawieniach MisioFlixa wykonywana jest i sprawdzana kopia; błąd blokuje zlecenie instalacji. Mechanizm nie przechwytuje ręcznej podmiany DLL ani instalacji poza panelem MisioFlixa. Pierwszą aktualizację 186→187 należy zabezpieczyć dotychczasowym backupem NAS/Jellyfin.
- Pełny ZIP: aktualne pliki JSON historii, rund, ukrytych/usuniętych wpisów resume, indeksu języków, stanu kolekcji, tokenów i bieżącego archiwum MAL, konfiguracja XML i eksport natywnych ocen użytkowników Jellyfin. Oceny są odczytywane partiami w zadaniu backupu, nie przy wyświetlaniu kart.
- Nie kopiujemy aktywnej bazy SQLite, całego serwera Jellyfin, kont/hasła, multimediów, plakatów ani historycznych kopii do wnętrza kolejnej kopii. Oddzielny dotychczasowy mechanizm archiwum MAL zachowany (limit liczby kopii 28–31 dziennych i 6 miesięcznych); stare kopie watch-history nie są kasowane, ale nie powstają kolejne dublujące kopie JSON. Techniczny `.bak` zachowany.
- Manifest: wersja formatu, wersja źródłowa i docelowa (dla aktualizacji), data, typ kopii i SHA-256 każdego pliku. Zapis tymczasowy, weryfikacja przed publikacją i rotacją, uprawnienia prywatne na Linuksie.
- Przywrócenie tylko na wersji źródłowej kopii. Panel planuje przywrócenie na następny restart, wykonuje kopię bezpieczeństwa przed zmianami, przywraca aktywne dane MisioFlixa i osobiste oceny, a przy błędzie próbuje wycofać zmiany. Nie zmienia kont i natywnego postępu Jellyfin. Niewystępujące w serwerze ID nie są tworzone. Nie synchronizuje przywróconych danych z MAL na siłę.
- Archiwa zawierają prywatne dane i tokeny MAL, nie są szyfrowane. Administrator powinien zabezpieczyć je poza NAS-em. Nie publikować ZIP-ów danych w GitHubie.

## Weryfikacja
572 testy Python, 84 skrypty Node.js (83 pełny przebieg + dodatkowy test bramki instalacji). Dodano test C# w istniejącym projekcie WatchRounds, który wykonuje rotację i przywrócenie na izolowanych danych. Kompilacja .NET, test C# i próba na rzeczywistym NAS-ie wymagają uruchomienia CI i sprawdzenia na serwerze.
