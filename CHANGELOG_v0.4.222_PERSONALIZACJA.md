# MisioFlix 0.4.222.0 – personalizacja wyglądu

## Zakres
- Nowy przycisk Personalizacja w menu MisioFlixa. Cztery widoki obszaru roboczego przeglądarki: telefon pionowo, telefon poziomo, tablet, komputer. Na telefonie edytor udostępnia tylko dwa widoki telefoniczne.
- Pięć niezależnych kontekstów: karuzele bibliotek, popouty bibliotek, karuzele propozycji (w tym własne), popouty propozycji, biblioteki natywne. Edytor z niezależnym przewijaniem ustawień i stale widocznym podglądem z rzeczywistego renderera kafelków Home i danymi przykładowymi.
- Ustawienia domyślne nieusuwalne; własne nazwane szablony (do 20 na profil), kopiowanie, zmiana nazwy, usuwanie, wybór aktywnego szablonu niezależnie dla każdego widoku. Pierwsza zmiana ustawień domyślnych tworzy szablon Mój wygląd; zapis jest jawny. Reset kategorii, widoku i aktywnych szablonów, bez usuwania innych szablonów.
- Zapis w istniejącym uwierzytelnionym home-preferences.json, z walidacją i atomowym zapisem. Nie zmieniono mechanizmu własnych karuzel ani historii oglądania. Dane personalizacji nie są powiązane z fizycznym urządzeniem.
- Naturalny układ na podstawie dostępnej szerokości. Telefon w pionie przy 100%: trzy pionowe kafelki, z możliwością zmiany ich wielkości. Tablet i komputer: rozmiary bazowe (biblioteka natywna 132 i 195 px), bez wymuszania liczby kolumn. Telefon poziomo: preferowany rozmiar 112 px. Karuzele i popouty mają osobne wartości bazowe. Bazowe wymiary wyznaczone z dotychczasowych reguł i zrzutu ekranu, nie z pomiaru na serwerze użytkownika.
- Pionowy/poziomy format 2:3 / 16:9 (w pionie telefonu tylko pionowy); poziome kafelki wykorzystują istniejącą grafikę z zachowaniem proporcji. Nie dodano wyszukiwania odrębnych grafik Backdrop.
- Regulacja wielkości, odstępów, narożników, tekstów, liczby linii, liczby gatunków, indywidualnych oznaczeń, flag, Play i i, ramek, elementów karuzel oraz popoutów. Obrys MAL nie ma przełącznika widoczności. Osobny licznik ukończonych ponownych obejrzeń (domyślnie ukryty) pochodzi z istniejącej liczby ukończeń minus pierwsze obejrzenie.
- Nie rozszerzono zakresu na Oglądaj dalej, Do obejrzenia, historię, szczegóły i statystyki. Te dodatkowe kategorie nie były zatwierdzone.

## Weryfikacja
- 615 testów Python, 112 skryptów Node.js. Nowy test appearance_222.cjs, dostosowanie trzech istniejących testów do nowych elementów UI, skryptu i opcjonalnego licznika.
- Chromium: symulowane biblioteki i rzeczywisty renderer kart Home, podstawiony serwer preferencji; 320×568, 390×844, 844×390, 768×1024, 1900×900. Sprawdzono rozmiary układu, widoczność paneli, zmianę rozmiaru, zapis i ponowne otwarcie. Nie jest to integracyjny test żywego Jellyfina. Brak SDK .NET w środowisku testowym; CI musi skompilować plugin.
