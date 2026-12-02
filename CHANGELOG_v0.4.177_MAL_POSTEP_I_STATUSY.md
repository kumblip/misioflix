# MisioFlix 0.4.177.0

Aktualizacja źródeł 0.4.176.0; zachowuje mechanizm finału 80%, historię rund i krawędzie odcinków z 176.

## MAL i stan oglądania
- Wstrzymane (on_hold): szaro-złota ramka (#93939d / #e6a23c).
- Porzucone (dropped): czerwono-złota ramka (#e04444 / #e6a23c).
- Oba statusy należą do filtra Rozpoczęte. Odcinki zachowują własne statusy i liczniki; fioletowa obwódka rozbieżności pozostaje niezależna.
- Import częściowego postępu pierwszego oglądania z już pobranych danych MAL lub zweryfikowanego archiwum. Przy jednoznacznej numeracji odcinków jeden wpis MAL opisuje tylko właściwy sezon. Przykład: 3/12 oznacza zielone E1–E3 (1×), różowe E4–E12, a przycisk kontynuacji wskazuje E4. OVA z odrębnym MAL ID nie jest zaliczana razem z sezonem.
- Możliwe uzupełnienie wcześniejszej pustej historii 175/176, o ile nie ma lokalnego odtwarzania, ręcznych zmian ani zapisanej pozycji. Nieznana/niejednoznaczna numeracja nie jest podstawą do przypisania konkretnych ukończeń.
- Zwiększanie historycznych liczników bez resetowania lokalnej aktywnej rundy, pozycji ani historii. Ponowny import tego samego postępu nie dodaje kolejnego ukończenia.
- Wznowienie odtwarzania usuwa lokalnie oznaczenie wstrzymania/porzucenia dla właściwego zakresu. Kolejny taki sam status z MAL nie przesłania wznowienia; zmiana statusu MAL pozwala zastosować nowe oznaczenie. To lokalna reguła prezentacji, a nie automatyczna edycja MAL.
- Szybki przycisk w szczegółach korzysta z następnego odcinka wynikającego z historii. Import nie dodaje samoczynnie tytułu do półki kontynuowania. Filtr propozycji uwzględnia stan lokalnej historii, a dla brakujących danych zachowuje źródło zastępcze MAL/Jellyfin.
- Pobranie danych MAL z serwera przy otwarciu szczegółów nawet przy istniejącym cache przeglądarki; nie dodano odpytywania zewnętrznego MAL z Home.

## Ograniczenia i weryfikacja
- Nie ma automatycznych zapisów do MAL ani masowego resetu natywnych flag Jellyfin.
- Jeśli lokalna historia była już edytowana lub odtwarzana, nie nadpisujemy jej częściowym importem. Takie przypadki wymagają indywidualnego rozliczenia.
- Testy Python: 561 zaliczonych (oraz 1 subtest). Node.js: 77 skryptów zaliczonych. Dodane scenariusze C# nie zostały uruchomione — środowisko nie ma SDK .NET. Nie wykonano testu na NAS-ie ani z rzeczywistym kontem MAL. Próba testu CSS w Chromium nie zakończyła się w limicie czasu.
- Wersja do testów, nie oznaczona jako zweryfikowana STABLE.
