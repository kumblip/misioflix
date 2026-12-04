# MisioFlix 0.4.241.0

- Personalizacja: wspólny nagłówek standardowych karuzel bibliotek i propozycji oraz podglądu; identyczne odstępy, czcionka, reguły zawijania i skalowanie przycisków. Podgląd wykorzystuje szerokość rzeczywistej karuzeli bieżącego widoku (jeżeli widoczna), a gdy jej brak – przewidywaną szerokość na podstawie wymiarów widoku i marginesów Home. Najpierw układ w rzeczywistych pikselach CSS, następnie dopasowanie wizualne całego podglądu przez transformację, bez wtórnego przeliczania tekstu.
- Moje karuzele: przy zwykłym otwieraniu wszystkie trzy sekcje zwinięte. Bezpośrednie wejście do edycji konkretnej własnej karuzeli nadal otwiera właściwą sekcję. Zapis, przywracanie i potwierdzanie wyjścia bez zmian.
- Do obejrzenia: okrągły kosz obok „i”, wspólna geometria. Pierwsze kliknięcie uzbraja czerwony kosz z etykietą „Na pewno?”, drugie zatwierdza. Kliknięcie gdzie indziej/Escape anuluje. Karuzela i popout korzystają z istniejącego zapisu i odświeżenia; błąd nie usuwa kafelka. Bez zmian historii, ocen ani MAL.
- Testy: rozszerzono przeglądarkowy test UI o zamknięte sekcje, ikonę kosza, błędy zapisu, pozycje i rozmiary przycisków oraz wariant 95% z ukrytymi strzałkami. Sprawdzono cztery widoki, w tym emulację telefonu. Zmieniono asercję dotyczącą początkowego stanu panelu.

Zakres nie obejmuje zielonego ptaszka ani optymalizacji dużych bibliotek. Nie zmieniono API ani zapisanych konfiguracji. Przykładowe nagłówki podglądu nie odtwarzają treści każdej własnej karuzeli. Testy z mock API; bez kompilacji .NET i rzeczywistego Jellyfin/Android.
