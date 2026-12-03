# MisioFlix 0.4.192.0 — Do obejrzenia

- Osobista, zapisywana na serwerze lista filmów i seriali (w tym anime), niezależna dla każdego użytkownika Jellyfin.
- Przycisk za Historią, karuzela strony głównej i dodawanie/usuwanie z popupu informacji o produkcji.
- Usuwanie z lokalnej listy po rzeczywistym rozpoczęciu odtwarzania; nie przy ręcznym oznaczaniu obejrzenia.
- Przy dodaniu anime można utworzyć wpis Plan to Watch w MAL tylko jeśli nie ma istniejącego wpisu. Nie nadpisujemy istniejących statusów, ocen ani liczników. Usuwanie lokalne nie usuwa wpisów MAL. Brak importu całej listy Plan to Watch.
- Lista dotyczy całych produkcji, nie pojedynczych sezonów i odcinków.
- watchlist.json jest objęty pełnymi kopiami MisioFlixa. Istniejąca historia nie jest migrowana.
- Wspólny bufor listy dla karuzeli i popupu, pobieranie kart partiami przez autoryzowany endpoint.
- Testy Python i Node: 581 / 87; dodano test C# trwałości i izolacji. Kompilacja .NET, test C# oraz rzeczywista integracja Jellyfin/MAL wymagają CI i NAS.
