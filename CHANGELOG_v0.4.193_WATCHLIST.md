# 0.4.193.0 — korekta listy Do obejrzenia

- Synchronizacja wyłącznie MAL → MisioFlix. Po zmianie statusu na inny niż Plan to Watch pozycja importowana znika po uzgodnieniu danych; lokalne pozycje mają osobne źródło.
- Ręczne odświeżenie/edycja MAL zapisują potwierdzony status lokalnie, zanim powstanie kolejny pełny backup MAL. Nie wykonujemy dodatkowych zapytań do MAL.
- Migracja 192: brak danych o źródle oznacza niejednoznaczność; dopasowanie daty importu, a przy braku możliwości rozróżnienia, potwierdzony status inny niż Plan to Watch usuwa nieoznaczony wpis anime. Można go dodać lokalnie ponownie. Nieznane pozycje pozostają.
- Karuzela Do obejrzenia domyślnie zwinięta, przycisk Pokaż/Ukryj. Pobieranie kart dopiero po rozwinięciu. Osobny przycisk menu bez zmian.
- Bez resetu danych i bez zmiany edytora MAL.
