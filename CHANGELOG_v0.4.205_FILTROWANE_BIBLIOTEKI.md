# MisioFlix 0.4.205.0 – pełny widok przefiltrowanej biblioteki

- Kliknięcie nazwy karuzeli bibliotecznej przy aktywnym ograniczeniu audio, napisów lub stanu oglądania otwiera siatkę wyników MisioFlixa, podobnie jak kliknięcie karuzeli gatunkowej.
- Wyniki wykorzystują ten sam indeks i identyczne warunki (AND) co karuzela. Ładowanie po 24 pozycje, z zachowaniem kolejności aktualnego trybu: ostatnio dodane, losowo lub ostatnio oglądane.
- W trybie losowym karuzela nadal ma limit pięciu kart, natomiast pełna siatka zawiera wszystkie pasujące pozycje w tej samej kolejności losowania.
- Przy braku ograniczeń (stany domyślne lub Wszystkie) oraz dla kolekcji zachowano dotychczasowe linki Jellyfina. Nie zmieniono górnej nawigacji bibliotek.
- Pusta lista otwiera komunikat o braku wyników. Otwieranie przed załadowaniem karuzeli korzysta z istniejącego indeksu, bez pobierania nieprzefiltrowanej biblioteki.
- Zachowano wspólną pamięć kart, autoryzację i anulowanie kolejki po zamknięciu widoku. Bez zmian bazy danych, ustawień i workflow publikacji.

Testy lokalne: 605 testów Python i 97 skryptów Node.js. Test regresji 205 korzysta z symulowanego API i DOM. Kompilacja .NET oraz integracja z rzeczywistym Jellyfinem wymagają weryfikacji.
