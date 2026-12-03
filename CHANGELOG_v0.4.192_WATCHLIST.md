# MisioFlix 0.4.192.0 — Do obejrzenia

- Osobista, zapisywana na serwerze lista filmów i seriali (w tym anime), niezależna dla każdego użytkownika Jellyfin.
- Przycisk za Historią, karuzela strony głównej i dodawanie/usuwanie z popupu informacji o produkcji.
- Usuwanie z lokalnej listy po rzeczywistym rozpoczęciu odtwarzania; nie przy ręcznym oznaczaniu obejrzenia.
- Poprawione wydanie 192 (zastępuje wcześniejszy ZIP 191→192): wyłącznie import MAL → MisioFlix dla Plan to Watch, bez eksportu. Dodanie/usunięcie zawsze lokalne, bez zapytań lub zmian MAL. Istniejący jawny edytor MAL pozostaje bez zmian.
- Import z istniejącego archiwum MAL przy odczycie listy, na podstawie autoryzowanych ID produkcji/sezonów z NFO. Tylko lokalnie dostępne anime; sezon jest przypisywany do serialu. Jedna produkcja na ID Jellyfin, także osobne warianty PL/ENG, jeśli oba są dostępne.
- Ponowna weryfikacja dopasowań po nowym archiwum lub po 24 h. Odświeżenie listy nie wymusza pobrania MAL. Istniejący harmonogram archiwum (72 h) pozostaje bez zmian.
- Lokalny wpis pozostaje do ręcznego usunięcia lub odtwarzania, nawet jeśli zdalny status zmieni się. Usunięcie jest zapamiętane w tym samym watchlist.json i blokuje ponowny automatyczny import danego ID, aż użytkownik doda je ręcznie. Nie importujemy planu starszego od faktycznego odtwarzania (lub bez daty po odtwarzaniu).
- Lista dotyczy całych produkcji, nie pojedynczych sezonów i odcinków.
- watchlist.json jest objęty pełnymi kopiami MisioFlixa. Istniejąca historia nie jest migrowana.
- Wspólny bufor listy dla karuzeli i popupu, pobieranie kart partiami przez autoryzowany endpoint.
- Testy Python i Node: 583 / 87; dodano test C# trwałości i izolacji. Kompilacja .NET, test C# oraz rzeczywista integracja Jellyfin/MAL wymagają CI i NAS.
