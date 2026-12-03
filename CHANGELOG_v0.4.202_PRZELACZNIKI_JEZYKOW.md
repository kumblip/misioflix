# MisioFlix 0.4.202.0 — domyślne języki karuzel i układ desktopowy

- Oba widoki otrzymują cztery pozycje przełączników: Audio → PL → niePL → Wszystkie; Napisy → PL → niePL → Wszystkie. Przy audio głośnik, przy napisach ikona CC w każdym stanie. Stan domyślny jest neutralny i nie nadpisuje zapisanych języków karuzeli.
- Ręcznie ustawione PL/niePL/Wszystkie zastępuje filtr karuzeli tylko w odpowiedniej kategorii (audio albo napisy); pozostałe odziedziczone opcje pozostają aktywne. Przy obu stanach domyślnych zapisane opcje karuzeli zachowują OR. Wszystkie usuwa ograniczenie odpowiedniego typu, a nie zmienia zapisanej konfiguracji. Powrót do stanu domyślnego odtwarza wybór danej karuzeli.
- niePL oznacza potwierdzoną obecność ścieżki innej niż polska (również w produkcji wielojęzycznej), a nie brak polskiej ścieżki. Brak danych nie jest potwierdzeniem języka. Bez dodatkowych skanów lub zapytań o ścieżki; wykorzystujemy indeks z wersji 201. W widoku bibliotek bez indywidualnych filtrów karuzel stan domyślny jest równoważny Wszystkie.
- Od 1000 px w panelu gatunków: po lewej pole wyszukiwania i przycisk łączenia, poniżej przyciski akcji i lista gatunków; po prawej kolejność karuzel. Na telefonie zachowana kolejność elementów z 201. Reflow podczas zmiany szerokości nie gubi niezapisanych wyborów.
- Domyślne stany Audio i Napisy mają zieloną paletę identyczną z aktywnymi przełącznikami w obu widokach, na PC i telefonie. Bez zmian w logice filtrowania.
- Nie zmieniono formatu zapisanych preferencji, backupów, workflow automatycznej publikacji ani harmonogramu odświeżania katalogów. Aktualizacja z 201 nie wymaga resetowania danych. Numer 0.4.202.0 zachowuje schemat wersjonowania wymagany przez workflow. Wersja rozwojowa, nie STABLE.

Testy: 605 Python, 95 skryptów Node.js; Chromium z symulowanym API 320/390/1280/1920 px, w tym reflow otwartego panelu, kolejność akcji, zapis i przeciąganie. Kompilacja .NET i rzeczywista integracja na NAS-ie nie zostały sprawdzone lokalnie.
