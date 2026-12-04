# MisioFlix 0.4.232.0 – etap 4: wspólny komponent plakatu i kafelka

- `MisioFlixMarks.posterContent` składa nagłówek plakatu, wspólny kontener liczników (w tym członkostwo w kolekcji), odrębne oznaczenie liczby filmów w kolekcji oraz gatunki. Home i natywne biblioteki korzystają z tej samej funkcji. Adaptery zachowują oryginalne klasy CSS i dane.
- `cardContent` składa standardowy kafelek Home, używany również w wyszukiwarkach, popoutach, kolekcjach, Do obejrzenia i podglądzie personalizacji. Wspólna funkcja `cardDescription` tworzy też opis dla natywnej karty.
- Nie podmieniamy elementów Jellyfina; natywna karta zachowuje linki, strukturę, tytuł, akcje i obsługę przewijania. Zachowano wariant kompaktowy Oglądaj dalej oraz modyfikacje układu Do obejrzenia. Ramki, flagi, oceny MAL i statusy nadal są aktualizowane przez dotychczasowe moduły.
- Bez zmian CSS, formatu preferencji, historii, filtrów, źródeł metadanych i odtwarzania.
- Testy: pełny zestaw Python/Node, nowy `shared_card_232.cjs`; porównanie DOM i geometrii przed/po w Chromium dla 390x844, 844x390, 768x1024, 1900x900. Testy z lokalnym testowym API, bez działającego serwera Jellyfin. Kompilacji .NET nie weryfikowano.
