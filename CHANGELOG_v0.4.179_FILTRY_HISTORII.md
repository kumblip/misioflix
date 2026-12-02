# MisioFlix 0.4.179.0 — liczniki i wyszukiwarki

- Znacznik liczby pełnych obejrzeń jest widoczny od 2×; wartość 1 pozostaje w historii oraz w atrybutach stanu. Niezależne fioletowe obramowanie MAL pozostaje widoczne.
- Wyszukiwarki anime oraz filmów i seriali mają wspólny filtr: Wszystkie, Obejrzane, Nieobejrzane, Obejrzane wielokrotnie. Dwa pierwsze stany oglądania dotyczą bieżącej rundy (Nieobejrzane obejmuje również rozpoczęte), ostatni korzysta z historycznej liczby pełnych ukończeń, również w trakcie kolejnej rundy. Próg całkowity od 2, porównanie >=, domyślnie 2.
- Filtr obejmuje cały zbiór pasujący do pozostałych kryteriów, nie tylko widoczne karty. Pozostałe filtry i paginacja bez zmian. Dane osobiste są w pamięci otwartej wyszukiwarki, nigdy w trwałym cache katalogu.
- Dane są pobierane z uwierzytelnionego `/local-watch` w partiach do 80, z opcjonalnym `includeNative=true` (fallback Jellyfin dla anime bez historii). Zdalne i archiwalne MAL są uzgadniane przez istniejący mechanizm na serwerze; brak zwróconych danych nie oznacza nieobejrzenia. W przypadku błędu wyszukiwarka oznacza wyniki jako niepełne, a przycisk Odśwież dane umożliwia ponowienie.
- Nie zmieniono formatu historii ani zasad rozliczania rund. Odczyt filtra może uzupełnić lokalną historię z MAL zgodnie z mechanizmem 177. Nie zapisuje zmian do MAL.

## Instalacja
Nałożyć pliki na wersję 0.4.178.0, nadpisując istniejące. Nie usuwać żadnych plików. Zbudować DLL w GitHub Actions. Wersja 179 nie wymaga migracji formatu bazy. Przed aktualizacją zalecana zwykła kopia zapasowa.

## Weryfikacja
556 testów Python i 78 skryptów Node.js zaliczone. Kompilacja .NET, test rzeczywistego Jellyfin/NAS i test całego interfejsu w przeglądarce nie były wykonane w tym środowisku.
