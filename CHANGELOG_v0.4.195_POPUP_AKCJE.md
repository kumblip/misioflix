# MisioFlix 0.4.195.0 — szybkie akcje w popupie i nagłówek listy

Paczka różnicowa dla 0.4.194.0. Nie wymaga resetowania danych.

- Przełącznik Pokaż/Ukryj karuzeli Do obejrzenia znajduje się bezpośrednio za tytułem. Pozostałe przyciski są po prawej po rozwinięciu; pusta lista nadal nie zajmuje miejsca.
- Popup „i” zawiera ręczne oznaczanie obejrzane/nieobejrzane w Jellyfin. W przypadku serii i sezonu wymagane jest potwierdzenie. Zapis korzysta z natywnego API PlayedItems, nie z raportowania odtwarzania; nie wysyła statusu do MAL ani nie tworzy zdarzenia historii odtwarzania. Istniejący mechanizm historii rund obsługuje zdarzenia TogglePlayed. Po zapisie odświeżane są wybrane podsumowania i pozycja przycisku Oglądaj.
- Filmy i seriale (także sezon/odcinek) mają tę samą kontrolkę osobistej oceny 1–10 co szczegóły. Uprawnienie i rola biblioteki są weryfikowane przez istniejący endpoint ocen.
- Anime (film/seria/sezon) ma przycisk Edytuj MAL otwierający istniejący formularz w obrębie popupu. Odczyt MAL dopiero po kliknięciu; zapis wyłącznie po świadomym zatwierdzeniu formularza. Zasady rozwiązywania NFO i identyfikatorów sezonów pozostają identyczne jak w szczegółach.
- Lista Do obejrzenia nadal jest lokalna; nie eksportuje Plan to Watch. Ręczna zmiana stanu Jellyfin nie jest faktycznym rozpoczęciem odtwarzania. Istniejące przyciski Oglądaj, Otwórz, Zamknij i Do obejrzenia pozostają.
- Nowe akcje korzystają z włączonych modułów local-watch/details/MAL; nie omijają ustawień kompatybilności. Stan native Played może różnić się od efektywnej ramki MAL/rundy — przycisk ręcznego oznaczania dotyczy Jellyfin.

Weryfikacja: 587 testów Python, 89 skryptów Node.js (w tym nowy test szybkich akcji); Chromium 390/1280/1920 px — symulowana karuzela i sąsiedztwo tytułu z przyciskiem, nie żywy serwer. Brak SDK .NET i rzeczywistej instancji Jellyfin/MAL w środowisku testowym.
