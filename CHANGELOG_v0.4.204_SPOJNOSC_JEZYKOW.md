# 0.4.204 — spójność flag i filtrów językowych

- Katalog lekki i flagi czytają jeden atomowo publikowany indeks z numerem rewizji. Odczyty w trakcie odświeżania korzystają z ostatniego kompletnego indeksu.
- Zmiana rewizji unieważnia pamięć katalogów i flag; przy przełączeniu języka sprawdzana jest mała rewizja (limit częstotliwości 5 s), bez ponownego skanowania strumieni. Nowy katalog jest pobierany przy zmianie rewizji. Zmieniono też przestrzeń kluczy IndexedDB.
- Dwa aktywne filtry nadrzędne audio PL i napisy niePL (EN) są obowiązkowe jednocześnie (AND). OR w zapisanej karuzeli dotyczy jej własnych opcji. Każdy ręczny stan (także Wszystkie) wyłącza CAŁE zapisane ograniczenie językowe karuzeli; obowiązują tylko nadrzędne filtry. Dopiero powrót obu przełączników do stanu domyślnego przywraca zapisane ustawienia. Zapis preferencji nie jest zmieniany.
- Angielskie napisy są dopasowywane przez en_subtitles, nie przez dowolne niepolskie napisy. Dotychczasowe oznaczenia i preferencje są zachowane.
- Bez resetu trwałych danych, bez zmian workflow publikacji. Indeks serialu nadal jest sumą dostępnych ścieżek jego odcinków, nie gwarancją dostępności obu ścieżek w każdym odcinku.
