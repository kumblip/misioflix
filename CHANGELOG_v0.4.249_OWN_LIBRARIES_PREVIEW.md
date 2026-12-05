# 0.4.249.0 — własne podstrony bibliotek (tryb testowy)

Aktualizacja źródeł względem 0.4.248.0. Domyślnie pozostaje dotychczasowy silnik. Na stronie głównej przycisk „Włącz własne biblioteki (test)” włącza nową nawigację w danej przeglądarce dla danego serwera. „Otwórz w Jellyfinie” na podstronie wyłącza tryb i wraca do natywnej biblioteki.

- Niezależna podstrona `#/home?mfLibrary=<id>&serverId=<id>` bez przechodzenia na natywną trasę biblioteki. Korzysta z istniejącego renderera kart MisioFlixa i odrębnych ustawień powierzchni biblioteki.
- Przekierowanie rozpoznanych odnośników menu, przycisków Home i nagłówków bibliotek, z zachowaniem obsługiwanych filtrów. Nie zastępuje zarządzania bibliotekami na serwerze.
- Rejestr bibliotek według ID, wspólne pobieranie listy, odświeżanie co 30 sekund w aktywnej karcie w warunkach obsługi widoku i po odzyskaniu fokusu. Potwierdzone usunięcie/utrata dostępu usuwa karty i odnośniki; błąd sieci nie oznacza usunięcia.
- Nowe biblioteki pojawiają się w nawigacji własnego widoku i przyciskach Home. Natywne menu: przekierowanie/zmiana nazwy rozpoznanych odnośników, bez samodzielnego dodawania brakujących pozycji do wewnętrznego menu Jellyfina.
- Katalog jednej biblioteki, sortowanie, filtrowanie, wyszukiwanie tytułu, ładowanie kart po 24 z przyciskiem ponowienia i automatycznym doładowaniem. Serwerowy endpoint sprawdza uwierzytelnienie, dostęp do biblioteki i członkostwo pozycji; odpowiedzi prywatne, bez cache HTTP. Odpowiedzi ze zmienionej sesji są odrzucane.
- Kolekcje pozostają na istniejącej podstronie. Historia, rundy, pliki multimedialne i ustawienia nie są kasowane przez rejestr.

## Ograniczenia

To pierwsza zintegrowana wersja testowa, nie końcowa wymiana silnika. Karty nadal wykorzystują HTML MisioFlixa; brak kompozycji w jedną grafikę, wirtualizacji, trwałego cache gotowych kart, synchronizacji przyrostowej wszystkich metadanych i pełnego odwzorowania funkcji natywnej biblioteki (np. zagnieżdżonych folderów, zaznaczenia zbiorczego i zapamiętywania pozycji). Obsługiwany katalog obejmuje filmy i seriale, w tym pozycje znormalizowane przez istniejący mechanizm katalogu. Nie gwarantuje identycznego wyglądu. Odświeżenie własnej podstrony pobiera aktualny katalog.

Testy Chromium używają rzeczywistego kodu JS i CSS oraz symulowanych odpowiedzi API, nie rzeczywistej instalacji Jellyfin. Nie ma w środowisku SDK .NET 10; kompilacja i działanie endpointu C# wymagają weryfikacji w CI/na serwerze. W razie problemu pozostawić tryb zgodności.
