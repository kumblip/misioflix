# 0.4.166 – izolacja natywnego Play, bibliotek i karuzel

Punkt odniesienia: 0.4.157 STABLE + zachowane funkcje Play i układu z 160–165. Nie zmieniono serwerowego katalogu, NFO, MAL, SIMKL, filtrów, limitów 10/25 ani tras bibliotek.

- Własne kontenery MisioFlixa nie są już oznaczane ogólną klasą `itemsContainer`; wykrywanie natywnej biblioteki pomija własne karuzele, wyszukiwarki i dodatkowe karty. Zachowano natywną trasę Anime PL (`/mixed`) i bramkę gotowości React.
- Własny mały Play w bibliotekach i natywnej wyszukiwarce, także na kartach doładowanych; tylko na obsługiwanych typach. Oryginalne elementy danych pozostają w DOM, ale nakładka jest ukrywana po utworzeniu własnego przycisku. Dla kart bez własnego natywnego handlera używany jest odizolowany kontener akcji Resume; bez wymuszania nawigacji do szczegółów.
- Przeciąganie myszką ma hamującą bezwładność; strzałki, przewijanie kółkiem i nowy gest przerywają ruch. Dotyk zachowuje przewijanie przeglądarki. Po doładowaniu kolejne karty mają tę samą szerokość.
- Zachowano mobilne trzy karty w karuzeli i zmniejszony główny plakat szczegółów z 165.

Testy: 630 Python, 84 Node; Chromium na odtworzonych układach 390/1440 px, doładowaniu 25 kart, drag/coast, strzałce i symulowanym natywnym handlerze. Brak kompilacji .NET i testu na rzeczywistym Jellyfinie. Zniknięcie Anime PL nie zostało odtworzone na serwerze; izolacja eliminuje możliwy konflikt kontenerów, ale nie dowodzi jego przyczyny.
