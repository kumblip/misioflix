# MisioFlix 0.4.200.0 — poprawki personalizacji 0.4.199

- Domyślny wybór propozycji gatunkowych jest pusty. Zapisany osobisty wybór pozostaje bez zmian.
- Dostępne gatunki pozostają osobnymi przyciskami z wyszukiwarką. Lista wybranych karuzel jest pionowa, z przeciąganiem, strzałkami i usuwaniem.
- Można dodać karuzelę łączącą gatunki (wszystkie / co najmniej jeden), obok karuzel jednogatunkowych.
- Odpowiedź API preferencji ma jawny format JSON; zapis jest weryfikowany przez odpowiedź POST i niezależny GET. Niepotwierdzony zapis wyświetla błąd, nie zamyka edytora. Dane nadal są oddzielne dla każdego użytkownika i objęte backupami.
- Tworzone i wczytywane są wyłącznie wybrane karuzele. Usunięte karuzele nie pozostają ukrytymi elementami DOM. Nie dotyczy to ogólnych katalogów wyszukiwania.
- Pełne katalogi dostępnych bibliotek nadal są przygotowywane w tle, pojedynczo, dopiero po zakończeniu początkowych odczytów strony głównej. Nowe pobrania ustępują aktywnemu wczytywaniu kart, wyszukiwaniu i odtwarzaniu.
- Bez resetowania plików danych użytkowników. Wersja rozwojowa, nie STABLE.

Testy lokalne: 595 Python, 94 skrypty Node.js; testy Chromium (symulowane API) na 320, 390, 1280, 1920 px. Kompilacja .NET i rzeczywiste zachowanie serwera wymagają weryfikacji.
