# MisioFlix 0.4.198.0 — osobiste karuzele

Wersja rozwojowa (nie oznaczona jako STABLE). Wymaga kodu 0.4.197.0.

- Pinezka obok nazwy karuzeli bibliotecznej lub gatunkowej na stronie głównej. Przypięte karuzele wyświetlają się na początku **swojego widoku**, w kolejności przypinania; odpięcie przywraca kolejność domyślną. Dotychczasowy przełącznik Propozycje/Biblioteki oraz Oglądaj dalej i Do obejrzenia pozostają bez zmian.
- Przycisk Wybierz gatunki obok Propozycje. Zapis do 48 gatunków, także pustego wyboru, anulowanie, przywrócenie domyślnych propozycji administratora. Istniejące kombinacje gatunków zachowują reguły AND/OR i zakres bibliotek. Nowe pojedyncze gatunki korzystają z katalogu dostępnego dla użytkownika; w przypadku gatunków należących do ograniczonych kombinacji zachowują ich zakres bibliotek.
- Jeden mały odczyt preferencji na otwarcie Home, zapis tylko po akcji użytkownika. Osobne dane per uwierzytelniony użytkownik, bez identyfikatora użytkownika w żądaniu. Plik `data/misioflix/home-preferences.json` zapisywany atomowo i objęty pełnym backupem. Brak migracji istniejących danych. Przy niedostępnym API dotychczasowe karuzele pozostają dostępne; personalizacja jest nieaktywna do ponownego wejścia.
- Wybór gatunków korzysta z istniejącego lekkiego katalogu propozycji, bez dodatkowego skanowania po zmianie wyboru. Jeżeli administrator nie skonfigurował żadnych propozycji, katalog jest teraz wczytywany także w celu udostępnienia wyboru osobistego. Tryby sortowania karuzel pozostają takie jak w 197.
- Testy: 593 Python, 92 skrypty Node.js; Chromium 320/390/1280/1920 px na symulowanym API. Brak weryfikacji kompilacji .NET i rzeczywistego serwera Jellyfin/NAS w środowisku roboczym.
