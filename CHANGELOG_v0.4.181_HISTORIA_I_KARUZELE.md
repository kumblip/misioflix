# MisioFlix 0.4.181.0 — historia oglądania i karuzele

Aktualizacja z 0.4.180.0. Zmiana dotyczy karuzel mediów na stronie głównej, nie sortowania wewnątrz natywnych bibliotek Jellyfin.

- Każda karuzela filmów, seriali i anime ma własny tryb „Ostatnio oglądane” obok „Ostatnio dodane”. Pokazuje tylko produkcje z historią, od najnowszej. Losowanie i najnowsze dodania pozostają niezależne. Karuzele kolekcji/BoxSet oraz karuzele propozycji gatunkowych nie zmieniają zachowania.
- Nowy przycisk „Historia” za MAL otwiera listę wszystkich dostępnych użytkownikowi filmów, seriali i anime z historią (ukończone, rozpoczęte, wstrzymane, porzucone, ponowne oglądanie, również wcześniej ukończone, oczekujące na powtórkę). Nie pokazuje pozycji nigdy nierozpoczętych.
- Każda produkcja jest widoczna raz, nie jako lista epizodów. Daty z lokalnego odtwarzania i Jellyfin oraz dostępne daty rozpoczęcia/ukończenia z archiwum MAL są używane do chronologii. Starsze wpisy bez daty trafiają na koniec (alfabetycznie); data importu nie jest datą oglądania.
- Wspólny, prywatny indeks na jeden montaż strony głównej, pobierany na żądanie. Przełączanie karuzel, przewijanie i otwarcie historii nie powtarzają odczytu. Przycisk „Odśwież historię” odczytuje indeks ponownie; powrót na stronę główną odświeża dane przy następnym użyciu. Po zmianie konta stare dane są odrzucane.
- Odczyt indeksu używa zapisanych statusów głównych produkcji. Dla starszych/brakujących rekordów korzysta z danych głównych pozycji Jellyfin i istniejącego lokalnego cache/archiwum MAL (mapowanie sezonów, bez zapytań o odcinki). Nie modyfikuje bazy historii ani MAL. Pełne karty pobiera partiami (10/25 w karuzeli, 24 w Historii), a ramki i liczniki pochodzą ze wspólnego indeksu. Nowe zapisane zdarzenia odtwarzania aktualizują datę ostatniej aktywności.

## Instalacja

Rozpakuj poprawkę do katalogu głównego działającej wersji 0.4.180.0, nadpisując pliki. Nie usuwaj istniejących plików. Uruchom build GitHub Actions. Nie resetuj historii; zalecana zwykła kopia zapasowa przed aktualizacją.

## Walidacja

562 testy Python i 80 skryptów Node.js przeszły. Nowy test symuluje 603 produkcje, równoległe karuzele, stronicowanie, usunięte pozycje, ponowne użycie indeksu i zmianę użytkownika. Dodane testy C# sprawdzają daty, izolację i brak zapisu podczas odczytu; nie wykonano ich lokalnie (brak SDK .NET). Nie wykonano pomiaru rzeczywistej wydajności na NAS ani pełnego testu z Jellyfin/MAL. Pierwsze budowanie indeksu nadal wymaga odczytu katalogu głównych pozycji i starszych brakujących statusów; szybkość zależy od NAS.
