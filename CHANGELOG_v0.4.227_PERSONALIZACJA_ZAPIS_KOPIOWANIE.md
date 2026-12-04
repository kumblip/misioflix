# MisioFlix 0.4.227.0 – zapis i kopiowanie personalizacji

- Kopiowanie „Do” przenosi wartości efektywne (także domyślne) do wybranej kategorii aktywnego szablonu docelowego widoku. Pozostawia źródłowy widok i kategorię w edytorze. Jeśli aktywny szablon docelowy to Domyślne, tworzy własny szablon wyłącznie dla celu (w tym samym widoku aktywuje jego edytowalną kopię). Nie zmienia innych kategorii docelowych.
- Kopiowanie zapisuje robocze zmiany razem z kopią. W razie błędu zapis nie jest potwierdzany; robocze wartości pozostają w edytorze.
- Zapisz zapisuje wszystkie robocze ustawienia i aktualizuje widok bez zamykania edytora. Każdy udany zapis aktualizuje punkt odniesienia dla Przywróć.
- Przywróć odtwarza wszystkie ustawienia z ostatniego potwierdzonego zapisu, zachowując bieżący widok/kategorię. Cofnij/Ponów nadal obejmuje ostatnich 10 operacji.
- Zmiana kategorii, widoku lub szablonu nie porzuca roboczych zmian. Wyjdź wymaga dwóch kliknięć (Wyjdź → Na pewno?). Wyjście odrzuca niezapisane zmiany. Przycisk X oraz Escape korzystają z tego samego potwierdzenia.
- Stopka mieści sześć przycisków; w razie potrzeby zawija na wąskim ekranie. Podgląd pozostaje widoczny.

Testy: pięć istniejących/nowych plików Node.js personalizacji; Chromium z testowym API na 320×568, 390×844, 844×390, 768×1024, 1900×900. Brak lokalnej kompilacji .NET i testu na rzeczywistym serwerze Jellyfin.

- Domyślne, Przywróć i Wyjdź wymagają dwóch kolejnych naciśnięć tego samego przycisku. Inne działanie anuluje potwierdzenie i przywraca pierwotny napis.
