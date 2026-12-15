# MisioFlix — nakładka na Jellyfin

MisioFlix jest wtyczką C# dla Jellyfin 12.4 (.NET 10), rozszerzającą natywny Jellyfin Web. Nie jest osobnym serwerem, nie wymaga dodatkowego portu ani podmiany plików Jellyfin Web. Uwierzytelnianie, biblioteki, uprawnienia, natywne metadane i odtwarzanie pozostają w Jellyfinie.

## Funkcje

- Strona główna, karuzele bibliotek, propozycje gatunkowe i własne, wyszukiwanie, kolekcje, widoki bibliotek i szczegóły.
- Personalizacja układu, filtrowanie, oznaczenia języków audio i napisów, metadane anime z NFO.
- Oceny osobiste Jellyfin i MAL, lista do obejrzenia, historia, rundy oglądania, statystyki i powrót z odtwarzacza.
- Integracja MAL: import, lokalne archiwum i ręczne edytowanie; automatyczny zapis listy MAL jest niedopuszczalny.
- Ustawienia administratora, diagnostyka, kopie zapasowe i kontrolowana aktualizacja.

## Repozytorium i instalacja

- `src/Jellyfin.Plugin.MisioFlix/` — kod wtyczki oraz osadzone zasoby Web.
- `tests/current/` — aktywne testy Python i Node; `tests/watch-rounds/` — testy C#.
- `tools/` — budowanie, publikacja oraz narzędzia testowe. Eksperymentalne i historyczne testy podlegają dalszemu audytowi.
- `main` — gałąź produkcyjna; `4.168-ulepszanie` — gałąź robocza, bez automatycznej publikacji.
- Numer wersji: `meta.json`; manifest Jellyfin: `manifest.json`.

Instrukcje: [instalacja i odzyskiwanie](INSTALACJA_UGREEN.md), [budowanie i wydanie](BUDOWANIE.md), [testy](TESTY.md), [changelog](CHANGELOG.md). Gotowe paczki produkcyjne: [GitHub Releases](https://github.com/kumblip/misioflix/releases). Nie instaluj źródłowego ZIP-a jako wtyczki.

## Bezpieczeństwo i dane

Zachowuj autoryzację użytkownika Jellyfin i izolację kont. Nie zapisuj plików multimediów ani NFO. Kopie zapasowe mogą zawierać prywatne dane i tokeny — nie publikuj ich w repozytorium. Zgodność i wydajność wymagają sprawdzenia na rzeczywistym serwerze; CI nie zastępuje testu na NAS-ie.

Kod C# przeznaczony do połączenia z GPLv3 Jellyfin; przy dystrybucji należy zachować warunki odpowiedniej licencji GPL. Grafiki w `Web/assets` zostały dostarczone przez użytkownika i są częścią jego identyfikacji wizualnej.

Dokumentacja historycznych wersji i starych łatek pozostaje w [archiwalnym drzewie Git](https://github.com/kumblip/misioflix/tree/a30f4852e8d4daab3abd5ec4f7cc6a02e4f73f66) oraz historii i tagach. Nie stosuj tych instrukcji do bieżącego wydania bez weryfikacji.
