# MisioFlix 0.4.206.0 – propozycja oceny i legenda oznaczeń

## Ocena po ukończeniu
- Zdarzenia rzeczywistego odtwarzania tworzą propozycję po nowym ukończeniu filmu lub pełnej rundy serialu. Anime z osobnym MAL ID sezonu otrzymuje propozycję po rzeczywistym ukończeniu tego sezonu; finał nie wywołuje dodatkowych propozycji za odcinki/sezony zaliczone wyłącznie automatycznie. Jednosezonowe anime z MAL ID w NFO serii może korzystać z edytora serii. Nie podstawiamy MAL ID pierwszego sezonu dla kolejnych sezonów.
- Zachowane zasady ukończenia MisioFlixa (w tym 80% finału). Ręczne TogglePlayed, import MAL, naprawa dawnej historii i samo zaliczenie przez NEXT nie tworzą propozycji.
- Propozycja czeka na wyjście z odtwarzacza. Sprawdzana na obsługiwanych stronach Jellyfin Web, po powrocie do aplikacji i po odtwarzaniu, z ograniczoną liczbą ponowień, bez ciągłego odpytywania. Zależna od aktywnych modułów skórki i szczegółów; anime także od modułu MAL.
- Film/serial używa dotychczasowej oceny osobistej Jellyfin 1–10. Anime otwiera istniejący edytor MAL z sugerowanym statusem ukończone. Ocena ani liczniki nie są zapisywane automatycznie; wymagany jest świadomy zapis formularza. Można pominąć propozycję lub zmienić dotychczasową ocenę. Brak powiązania MAL dla wielosezonowego anime oznacza brak propozycji dla niepowiązanego sezonu.
- Identyfikator propozycji i jej potwierdzenie są zapisane per użytkownik w `watch-history.json`, w ramach istniejącego zapisu atomowego i backupów. Propozycja jest aktualna przez 48 h; ponowne ukończenie może dać nową. Odczyt weryfikuje uprawnienia Jellyfin. Ponowienie starego potwierdzenia nie usuwa nowszej propozycji.

- Tylko w automatycznej propozycji oceny MAL w kafelku „Obejrzane odcinki” (pod dotychczasową wartością) oraz w etykiecie pola edycji wyświetlana jest liczba odcinków ukończonego sezonu z Jellyfin (także gdy MAL ID pochodzi z NFO serii). Brak danych nie jest zastępowany liczbą z całej serii. Pole i zapis MAL pozostają bez zmian.

## Legenda
- Przycisk `Legenda` po Historii i Do obejrzenia w menu MisioFlixa.
- Różowe, złote, zielone, zielono-różowe, zielono-złote, szaro-złote i czerwono-złote ramki; niezależny fioletowy obrys MAL.
- Łapki sezonów, odcinków, numeru sezonu i osobistej oceny, licznik obejrzeń od 2×, kolekcje i kształty flag PL/EN: koło (audio), romb (napisy), pięciokąt (obie ścieżki).
- Dwie kolumny na komputerze, jedna na telefonie. Legenda korzysta z istniejących kolorów i lokalnie rysowanych ikon; nie wymaga zapytań API.

## Weryfikacja
- Utrzymywany zestaw Python/Node i test przeglądarkowy na symulowanym API.
- Dodane scenariusze C# w istniejącym projekcie WatchRounds; wymagają uruchomienia w CI z .NET. Nie testowano na rzeczywistym serwerze NAS ani na koncie MAL.
- Wersja rozwojowa. Nie zmieniono automatycznej publikacji ani mechanizmu aktualizacji NAS.
