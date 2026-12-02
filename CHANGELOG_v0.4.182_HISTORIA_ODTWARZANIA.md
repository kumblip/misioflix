# MisioFlix 0.4.182.0 – historia faktycznego odtwarzania

Poprawka do 0.4.181.0. Rozpakować do głównego katalogu projektu, nadpisać pliki i uruchomić build. Nie usuwać ani nie resetować `watch-history.json`.

## Zmiany

- Zakładka Historia i wszystkie niezależne przełączniki Ostatnio oglądane w karuzelach bibliotecznych korzystają z jednego indeksu rzeczywistego odtwarzania. Karuzela ogranicza wyniki do własnej biblioteki, Historia jest zbiorcza.
- Źródłem są wyłącznie zapisane przez MisioFlix daty zdarzeń odtwarzania (`LastPlayback`, rzeczywiste `start`/`complete`). Zachowane są wcześniejsze wiarygodne zapisy MisioFlixa. Nie importujemy dat natywnych Jellyfin ani dat MAL. Zdarzenia ręcznego oznaczenia, importu, automatycznego zaliczenia/naprawy finału i `next` nie wyznaczają daty.
- Indeks pozytywnych ID głównych produkcji jest budowany raz w pamięci na użytkownika z istniejących zapisów. Aktualizują go zdarzenia odtwarzania; nie wymaga osobnego pliku ani migracji danych. Daty są trwale zapisywane w dotychczasowym pliku historii, także przy zaakceptowanym zakończeniu sesji już zaliczonego odcinka. Powtórzone lub odrzucone zdarzenia nie przesuwają daty.
- API historii pobiera tylko autoryzowane główne produkcje o zapisanym odtwarzaniu, w partiach do 80 ID, bez skanowania katalogu/odcinków, bez odczytu dat native/MAL i bez zapisywania historii przy wyświetlaniu. Pusty indeks nie wymaga odczytu katalogu. Starsze podsumowania bez indeksu statusów mogą zostać obliczone jednorazowo w pamięci z własnego zapisu.
- Status, liczniki, rundy, oznaczenia MAL i kopie zapasowe zachowują dotychczasowe mechanizmy; chronologia jest niezależna od zmian statusu. Ręczne odznaczenie wcześniej odtwarzanej produkcji nie usuwa jej z historii.
- Wspólny cache interfejsu działa jak w 181: ponowne wejście na stronę główną lub ręczne odświeżenie historii odczytuje nowe dane. Zmiana trybu karuzeli i paginacja korzystają z bieżącego indeksu. Odtwarzanie przez inne klienty Jellyfin tego samego użytkownika jest uwzględniane, o ile serwer zgłasza obsługiwane zdarzenia.

## Weryfikacja

- 563 testy Python i 80 skryptów Node.js zaliczone; test karuzel obejmuje 603 produkcje, sortowanie, pomijanie brakujących/nieprawidłowych dat, współdzielony indeks i izolację kont.
- Zaktualizowano asercje statyczne dotyczące zmienionej logiki; dodano przypadki testowe C# w istniejącym projekcie testowym.
- Kompilacja .NET i wykonanie testów C# oraz test na NAS-ie nie zostały wykonane (brak SDK .NET i serwera w środowisku testowym). Wersja do testów, nie potwierdzona jako stabilna.

## Test na NAS-ie

1. Otworzyć Historię: produkcje zapisane wyłącznie na MAL nie powinny się pojawić.
2. Uruchomić na chwilę film i odcinek; wrócić na Home. Obie produkcje powinny trafić na początek odpowiednich karuzel i historii zbiorczej.
3. Zsynchronizować MAL oraz ręcznie oznaczyć inny, nigdy nieodtwarzany tytuł: lista i kolejność odtwarzania nie powinny się zmienić.
4. Zrestartować serwer; historia powinna pozostać. Nie zmieniać ani nie kasować dotychczasowej bazy.
