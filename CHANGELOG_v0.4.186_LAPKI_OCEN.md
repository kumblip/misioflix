# MisioFlix 0.4.186.0 – łapki ocen lokalnych

- Karty natywne Jellyfin oraz plakaty MisioFlixa pokazują osobistą ocenę 1–10 z różową łapką pod licznikami sezonów i odcinków, w istniejącej ramce statystyk. Brak oceny = brak znacznika.
- Anime zachowuje mechanizm MAL, niezależnie od lokalnej oceny.
- Po potwierdzonym zapisie oceny zmieniane są odpowiednie karty i pamięć podręczna bieżącej sesji, bez dodatkowych zapytań API. Odświeżenie strony pobiera stan z serwera; zmiana na innym urządzeniu nie jest natychmiast synchronizowana w otwartej karcie.
- Bez zmian w zapisie historii, bazie Jellyfin, formularzu ocen i synchronizacji MAL.
- Testy: 567 Python, 83 skrypty Node.js. Kompilacja .NET i rzeczywisty widok na NAS-ie nie były sprawdzane.
- Pakiet zawiera również test detail_quick_play_171.cjs z hotfixu CI 185.
