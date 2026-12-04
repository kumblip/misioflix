# MisioFlix 0.4.221.0 — alfabetyczny wybór gatunków i wielokrotny wybór rodzaju

- Pełna lista gatunków w edytorze własnych karuzel oraz wyniki wyszukiwania w polskim porządku alfabetycznym.
- Gatunki jako standardowy zwijany panel edytora, domyślnie zamknięty. Po rozwinięciu jedna pełna lista alfabetyczna z wyszukiwarką i trybami AND/OR/NOT. Bez paska popularnych gatunków. Licznik wyboru pozostaje widoczny po zwinięciu.
- Niezależne przyciski Filmy, Seriale, Anime. Wybrane zielone, niewybrane neutralne. Domyślnie wszystkie trzy; wymagany przynajmniej jeden rodzaj. Zachowany podział anime (także filmy anime) i pozostałe filmy/seriale.
- Wsteczna zgodność z definicjami pojedynczego rodzaju; zmiana zapisywana per profil. Bez zmian w regułach AND/OR/NOT i głównych przełącznikach.
- Sprawdzono składnię JavaScript, testy custom_carousels_220 i custom_genre_order_221 oraz custom_kind_multi_221 i edytor z testowym API w Chromium na pięciu rozdzielczościach. Kompilacja .NET i rzeczywisty Jellyfin niezweryfikowane.
- Podgląd wyników: przycisk i licznik na górze edytora, całkowita liczba pasujących pozycji przed listą maksymalnie pięciu przykładów. Sprawdzenie bez nazwy, ponowienie podczas pobierania bez mnożenia żądań katalogu, unieważnienie wyniku po zmianie warunków oraz ochrona przed spóźnionymi odpowiedziami.
