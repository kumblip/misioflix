# 0.4.165 — karuzele i plakat mobilny

- Własne karuzele Home (propozycje, biblioteki, Oglądaj dalej) zachowują stałą szerokość obszaru przewijania mimo użycia natywnego kontenera akcji Jellyfina.
- Wymuszony jeden poziomy rząd kart; trzy plakaty na szerokość telefonu, niezależnie od doładowania kolejnych pozycji.
- Główny plakat szczegółów na telefonie: 70% poprzedniego ograniczenia szerokości (270 → 189 CSS px); panele MAL/SIMKL i szybkie wznowienie bez zmian.
- Bez zmian JS odtwarzania, przewijania i katalogów z 164; nie ingerujemy w natywne karuzele szczegółów ani wyszukiwarkę.
