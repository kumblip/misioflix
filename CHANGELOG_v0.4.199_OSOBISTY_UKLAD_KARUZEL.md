# MisioFlix 0.4.199.0 — indywidualny układ strony głównej

Scalona poprawka do 0.4.198.0. Zastępuje wcześniejsze paczki robocze 199, 200 i 201, które nie zostały wdrożone. Wersja rozwojowa; ostatnia stabilna: 0.4.190.0.

- Usunięto pinezki. Wybierz gatunki / Wybierz biblioteki to ostatni przycisk odpowiedniego widoku. Własny wybór widoczności i kolejności karuzel jest zapisywany na serwerze osobno dla każdego użytkownika i widoku, w istniejącym pliku preferencji objętym backupem.
- Biblioteki mają własne filtry audio, napisów i stanu oglądania, domyślnie wszystkie. Filtry propozycji są ukryte w widoku bibliotek i odwrotnie. Kolekcje nie podlegają filtrom mediów. Przełącznik Uwzględnij anime dotyczy tylko propozycji.
- Usunięto z ustawień administratora widoczne edytory układu karuzel i zestawów propozycji. Zachowano techniczne ustawienia ścieżek i ról bibliotek. Stare pola globalne pozostawiono dla zgodności z poprzednimi wersjami, ale nie są już źródłem układu.
- Lista bibliotek pochodzi z bieżących, autoryzowanych widoków Jellyfina; globalna karuzela kolekcji pozostaje niezależna. Nowe dostępne biblioteki pojawiają się w wyborze. Każdy gatunek obecny w dostępnym katalogu jest osobną propozycją, bez dawnych globalnych kombinacji AND/OR. Domyślna konfiguracja obejmuje pełną aktualną listę. Zapisany indywidualny wybór pozostaje ograniczeniem widoczności; nowe pozycje są dostępne w panelu. Pełny wybór gatunków zapisuje tryb dynamiczny (null) i osobistą kolejność.
- Panel gatunków: u góry pełna alfabetyczna lista przycisków z wyszukiwaniem nazwy i zaznaczeniem wybranych pozycji; poniżej osobna przewijana poziomo lista wyłącznie wybranych gatunków. Kliknięcie dopisuje gatunek na końcu lub usuwa go z listy. Przeciąganie uchwytu myszą/palcem oraz strzałki lewo/prawo zmieniają kolejność. Górna lista pozostaje alfabetyczna.
- Panel bibliotek: wybór widoczności oraz kolejności za pomocą przeciągania i strzałek góra/dół. Oba panele zachowują zapis, anulowanie i przywracanie domyślnych.
- Jeden indeks gatunków i ich pul, bez skanowania katalogu osobno dla każdego gatunku. Zawartość karuzel pozostaje leniwie ładowana. Zmiana zestawu dostępnych bibliotek unieważnia stary cache. Katalog propozycji odświeżany przy odczycie po 24h lub ręcznie. Limit bezpieczeństwa zapisu preferencji: 4096 pozycji.
- Nie usuwamy danych użytkowników, klasyfikacji bibliotek ani ścieżek. Bez zmian w historii, liście Do obejrzenia i synchronizacji MAL.

Kompilacja .NET i rzeczywista integracja na NAS-ie wymagają weryfikacji.
