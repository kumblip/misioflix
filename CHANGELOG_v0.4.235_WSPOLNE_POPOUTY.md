# MisioFlix 0.4.235.0 – etap 7: popouty i biblioteki

- Wspólny szkielet `createListingShell` i montowanie `mountListing`: wyszukiwarki anime i filmów/seriali, popouty bibliotek i propozycji, historia, Do obejrzenia, Aktualizuj MAL-a, Moje statystyki. Zachowane klasy i warianty nagłówków, treść, dostępność, zamykanie i powrót fokusu.
- Wspólne `bindListingFeed` dla popoutów bibliotek/propozycji, historii i Do obejrzenia; usuwa nasłuchy i obserwatora po zamknięciu. Po błędzie przycisk umożliwia ręczne ponowienie bez automatycznego ponawiania podczas przewijania. Dotychczasowe rozmiary stron i źródła danych zachowane.
- Wspólne `nearFeedEnd` i `observeFeed` w marks.js dla przewijania i doładowania, także w natywnych bibliotekach oraz katalogu kolekcji. Wyszukiwarki używają wspólnego obliczania odległości do końca listy.
- Natywne biblioteki zachowują własny adapter, zapytania i weryfikację filtrów Jellyfina oraz oddzielny kontener dodatkowych kart. Nie zmieniono DOM kart zarządzanych przez React, API, CSS ani schematu preferencji.
- Panel zarządzania karuzelami bez zmian. Popout informacji „i”, legenda oraz edytor personalizacji nie są częścią wspólnego szkieletu list.
- Weryfikacja: 615 testów Python, 122 skrypty Node.js; Chromium 390×844, 844×390, 768×1024, 1900×900 (popouty bibliotek/propozycji, 24+24+5, retry, zamykanie i spóźniona odpowiedź, wspólny observer). Testy przeglądarkowe z danymi testowymi, nie na działającym Jellyfinie. Kompilacja .NET niezweryfikowana.
