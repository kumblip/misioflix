# 0.4.256.0 — statusy przyrostowe, katalog, watchlista, diagnostyka

Aktualizacja różnicowa względem 0.4.255.0. Nie zmienia CSS, ustawień personalizacji ani jakości obrazów.

## Indeks oglądania
- Kompletne zdarzenie lokalnego statusu oznacza tylko zmienione filmy/seriale; odcinek lub sezon z potwierdzonym `rootId` wskazuje serial. Zdarzenie niekompletne, brak powiązania, zmiana konta, MAL lub uprawnień, przekroczenie limitu 80 korzeni i wygaśnięcie wymagają pełnego odczytu.
- Autoryzowany GET `home/recommendation-watch-status?ids=...` używa tej samej projekcji i reguł historii, włącznie z danymi Resume; nie ufa wartości statusu dostarczonej przez przeglądarkę. Brak pozycji w odpowiedzi usuwa odpowiedni wpis. Wynik innego użytkownika lub generacji jest odrzucany.
- Częściowy odczyt nie przedłuża 20-sekundowej ważności pozostałej części indeksu. Nie ma trwałego zapisu statusów. Liczniki `watchIndex.partialReads`, `partialRows`, `partialFallbacks`.

## Katalog
- W autoryzowanym katalogu kompaktowym konkretnej biblioteki anime nie wykonujemy zbędnego odwrotnego odczytu przynależności każdego elementu; inne ścieżki zachowują poprzednie mapowanie. Nie agregujemy zestawów gatunków, których endpoint sync nie zwraca.
- Serwerowy indeks odcisków SHA-256: klucz obejmuje potwierdzoną tożsamość serwera, użytkownika, bibliotekę i ID pozycji. Ponowne wykorzystanie odcisku tylko po porównaniu wszystkich 14 pól aktualnego autoryzowanego wiersza, z uwzględnieniem kolejności tablic i statusu dostępności języka. Limit 8192 wpisów, 8 MiB szacowanego rozmiaru, 2 minuty bez użycia (wygasłe wpisy sprzątane podczas odczytów). Indeks nie zapisuje tokenów.
- Nadal wykonujemy autoryzowany odczyt całego katalogu i sprawdzanie NFO; nie jest to jeszcze pełna przyrostowa aktualizacja serwerowego katalogu. Protokół IndexedDB z 0.4.255.0 bez zmian.

## Watchlista
- Jeżeli nie ma planów MAL i nie ma lokalnych wpisów wymagających uzgodnienia z tym kontem MAL, pomijamy kosztowny odczyt katalogu. Celowo lokalne wpisy pozostają bez zmian. Wpisy starszego typu bez źródła i wpisy pochodzące z aktualnego konta MAL nadal podlegają uzgodnieniu.
- Jeżeli uzgodnienie jest potrzebne, projekcja mapowania pobiera tylko ID, typ, powiązanie sezonu z serialem i MAL ID. Zachowuje autoryzację, klasyfikację anime, źródło NFO oraz dotychczasowe reguły importu. Bez obliczania zbędnych flag i zestawów gatunków. Nie odczytuje historii odtwarzania, gdy nie ma kandydatów do importu.

## Diagnostyka
- Wcześniej uruchomiony rejestrator zachowuje checkpoint podczas przejściowego braku tokenu poza ekranem logowania. Odzyskuje pomiar na pageshow, focus i powrocie widoczności. Zmiana użytkownika, jawny ekran logowania i limit sesji nadal chronią przed mieszaniem danych.
- Eksport z panelu najpierw podłącza aktualny getter API; raport tylko serwerowy otrzymuje czytelny powód braku aktywnej sesji przeglądarkowej. Nie uruchamiamy diagnostyki bez zgody.

## Weryfikacja
- 628 testów Python (w tym statyczne kontrakty C#), 135 skryptów Node.js.
- Chromium z symulowanym API: 7 scenariuszy uruchamiania; odzyskanie pomiarów po czasowym braku tokenu i przeładowaniu, odtworzenie segmentów, izolacja użytkowników, jawne logowanie; katalog 603 pozycji, potwierdzenie bez ponownego przesyłania, usunięcie, odmowa dostępu; przełącznik z przygotowanym indeksem, częściowy odczyt statusu i pełny odczyt po niejednoznacznym zdarzeniu; wirtualizowane karuzele i popouty na 4 rozmiarach ekranu.
- Testy trwałości korzystają z symulowanego sessionStorage/IndexedDB. Brak SDK .NET 10 i realnego NAS w środowisku testowym; nie wykonano kompilacji C# ani pomiarów oszczędności serwera. Nowa logika serwerowa zweryfikowana testami źródłowymi, wymaga testu integracyjnego na Jellyfinie.
