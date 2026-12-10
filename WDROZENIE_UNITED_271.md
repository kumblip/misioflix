# United 0.4.271.0 — kontrola przed wdrożeniem

Paczka kumulacyjna plików do nałożenia na czyste źródła 0.4.268.0, nie gotowa DLL. Nie instalować pośrednich wersji 269/270/271. Zachować stare bazy, pliki historii, konfigurację i kopię działającego pluginu.

1. Nałożyć paczkę na osobną gałąź testową. Nie publikować na main: istniejący release.yml może automatycznie wydać wersję po pushu na main.
2. Uruchomić workflow „MisioFlix — build dla Jellyfin 12.4” na gałęzi testowej (jeżeli GitHub udostępnia workflow_dispatch dla tej gałęzi) lub uruchomić jego polecenia w środowisku .NET 10. Automatyczna publikacja wymaga udanych testów Python, Node, C# i dotnet publish. Nie ma dodatkowego obowiązkowego etapu instalowania przeglądarki. Nie pomijać niezaliczonych obowiązkowych etapów.
3. Po kompilacji sprawdzić DLL w odseparowanej instancji Jellyfin z kopią danych, a nie na produkcyjnym NAS. Potwierdzić dostępność natywnego dostawcy SQLite, uruchomienie usług i poprawną migrację każdego profilu (w tym kont MAL), dane odcinków, rundy, watchlistę, oceny i uprawnienia. Zweryfikować zmianę profilu oraz dostęp do prywatnych bibliotek.
4. Porównać kopie starych magazynów przed i po migracji. Sprawdzić działanie przygotowania i ponownego odświeżenia, pojedynczej zmiany MAL, dodania/usunięcia produkcji, zmiany NFO, ramek, wszystkich karuzel, wyszukiwania i personalizacji na co najmniej dwóch urządzeniach. Przetestować kopię i przywrócenie na testowej instancji, wraz z błędem niekompletnej kopii.
5. Zmierzyć rzeczywistą pamięć, CPU, rozmiar bazy i wolne miejsce (512 MiB jest teraz ostrzeżeniem, nie limitem). Dane źródłowe nie podlegają czyszczeniu katalogu. Kopia pełnej bazy nadal wymaga pamięci na jej bajty.
6. Nie przechodzić do produkcji przed zaliczeniem powyższych kontroli. Powrót do 268 zachowuje stare magazyny, ale nie odtwarza automatycznie późniejszych zapisów wykonanych w United.

Ograniczenia: nie zweryfikowano kompilacji C# ani integracji z Jellyfinem w środowisku przygotowania tej paczki. Test rzeczywistego IndexedDB zatrzymała blokada nawigacji przeglądarki. Wspólny globalny odczyt Jellyfin oraz serwerowe indeksy wszystkich własnych karuzel nadal są częściowe; pozostały nieaktywne symbole starej implementacji. Nie ma gwarancji braku błędów.
