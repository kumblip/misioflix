# 0.4.209.0 — menu, status, karuzele, legenda

- Zachowano logikę filtra oglądania w propozycjach i bibliotekach. Domyślna etykieta to 🚦 Status, a suwak przechodzi kolejno od prawej do lewej.
- Przyciski konfiguracji gatunków i bibliotek mają wspólną nazwę 🎞️ Karuzele i zieloną paletę.
- Legenda 📜 przeniesiona do stałego przycisku w prawym dolnym rogu; strzałka przewijania jest po jej lewej stronie.
- Rozpoznawane natywne logo nagłówka zastąpione istniejącą grafiką MisioFlixa. Na komputerze logo w banerze jest ukryte tylko przy rozpoznanym nagłówku; na telefonie pozostaje klikalne.
- Przycisk ☰ w menu włącza edycję. Kliknięcie oznacza lub odznacza ukrycie; przeciągnięcie palcem lub myszką ustala kolejność. Ponowne kliknięcie ☰ zapisuje ustawienia lokalnie dla użytkownika i serwera (bez synchronizacji pomiędzy urządzeniami).
- Testy regresji menu, statusu i legendy; zachowane testy odczytu historii bez zapisu danych MAL do localStorage.

- W edytorze menu dostępna jest opcja 📜 Legenda. Po zapisaniu ukrycia przycisk nie jest tworzony (istniejący jest usuwany), a strzałka wraca do prawego rogu. Domyślnie legenda jest włączona.

- Wzmocniono fioletowy obrys MAL do 4 px i jaśniejszego odcienia.
- Dodano edytowalny skrót Aktualizuj MAL-a: lista anime z lokalnym malPending, z osobnymi sezonami, bez automatycznego zapisu do MAL.

- Edytor menu: dwa poziomy, przeciąganie między nimi, oddzielna linia dla drugiego poziomu. Pusty (lub całkowicie ukryty) drugi poziom nie ma kontenera poza edycją. Dotychczasowe ustawienia zachowują kolejność i widoczność; przypisanie do poziomu jest zapisywane lokalnie w tym samym kluczu.
