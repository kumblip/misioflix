# MisioFlix 0.4.264.0

Aktualizacja przyrostowa na 0.4.263.0 CI Fix 2. Celem jest ograniczenie powtórnej pracy, bez nowych metryk diagnostycznych.

- LocalWatch: blokada przed kolekcjonowaniem DOM, repaint konkretnych kart, kontynuacja tylko dla kolejki lub brakujących identyfikatorów; usunięcia w wirtualnej bibliotece nie wymuszają pełnego skanu. Zmiany konta i ręczne zmiany nadal unieważniają dane i odrzucają spóźnione odpowiedzi.
- Home: anulowanie nieaktualnych odczytów indeksu statusów po opuszczeniu widoku lub zmianie tożsamości; przy kompletnych zmianach lokalnych unieważnianie odpowiednich kart zamiast całej puli. Niekompletne zmiany zachowują pełną ścieżkę.
- Flagi: ograniczona, pięciosekundowa deduplikacja braku wyniku wyłącznie po poprawnej odpowiedzi z rewizją; bez wymyślania flag.
- Serwer: mniej alokacji podczas klasyfikacji bibliotek i odczytu historii; równoległy odczyt dokumentów widoczności kontynuacji pod wspólną blokadą. Zachowana autoryzacja i izolacja użytkowników.
- Panel administracyjny / MisioFlix / Diagnostyka: Wyczyść cache do testu pierwszego wejścia. Czyści dwa magazyny katalogów IndexedDB w aktualnej przeglądarce (wszystkie zapisane zakresy), odtwarzalne cache NFO, mapowania, fingerprintów na serwerze oraz oznacza indeks językowy do ponownego wczytania. Zwalnia znacznik ostatniego importu dla aktualnego użytkownika. Nie usuwa trwałych danych profili, tokenów, historii, ustawień, indeksu językowego na dysku ani plików multimedialnych. Endpoint dostępny dla administratora. Nie czyści natywnego cache Jellyfin, cache HTTP obrazów ani cache systemu operacyjnego. Zamknąć inne karty i zatrzymać odtwarzanie; zapisać ustawienia i zakończyć poprzedni pomiar, kliknąć, po przeładowaniu rozpocząć nowy pomiar, następnie wejść na Home. Pozostałe aktywne klienty mogą rozgrzać cache serwera.

## Walidacja
- Python: 45 wcześniejszych i 3 nowe testy przeszły; 11 zablokowanych brakującymi plikami pełnego repozytorium.
- Node: 14 wcześniejszych skryptów przeszło, 4 zablokowane brakującymi zależnościami; dwa nowe testy mechanizmu IndexedDB na mocku przeszły. Składnia zmienionych JS i osadzonego skryptu konfiguracji poprawna.
- Chromium: rzeczywisty LocalWatch na izolowanym DOM i mocku API: 40 kart, 2 pełne skany -> 1, 80 kandydatów -> 40, jedno zapytanie w obu wersjach; 140 kart obsłużone w partiach, opóźniona odpowiedź po zmianie profilu nie zostawiła starych dekoracji. Test wirtualnego okna z 603 pozycjami: 37 renderów pod obciążeniem, 42 zamontowane karty, maks. jeden równoczesny odczyt. Weryfikacja rzeczywistego IndexedDB zablokowana przez politykę nawigacji Chromium w środowisku testowym.
- Nie zweryfikowano kompilacji .NET, pełnego CI ani wydajności na NAS. Nie wprowadzono ryzykownego skrótu autoryzacji lub rewizji katalogu. Koszt pełnego mapowania, pełnego katalogu i projekcji statusów nie jest rozwiązany w całości; brak podstaw do deklaracji poprawy wszystkich metryk na podstawie testów izolowanych.
