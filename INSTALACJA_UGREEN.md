# Instalacja, aktualizacja i odzyskiwanie — Jellyfin 12.4

## Instalacja i aktualizacja

1. Zabezpiecz konfigurację i dane Jellyfin, w tym dane MisioFlixa. Na UGREEN z Dockerem sprawdź rzeczywiste mapowanie woluminu `/config`; nie zakładaj konkretnej ścieżki hosta.
2. Używaj wydania zgodnego z Jellyfin 12.4, opublikowanego w [repozytorium MisioFlix](https://github.com/kumblip/misioflix/releases). Manifest katalogu wtyczek: https://raw.githubusercontent.com/kumblip/misioflix/main/manifest.json.
3. Aktualizację najlepiej zlecić z ustawień MisioFlixa, gdzie kopia zapasowa poprzedza instalację. Przy ręcznej instalacji lub instalacji poza panelem wykonaj własną zweryfikowaną kopię — wtyczka nie przechwytuje takich operacji.
4. Przy ręcznej instalacji użyj zbudowanego ZIP-a zawierającego `Jellyfin.Plugin.MisioFlix.dll` i `meta.json`; zachowaj układ wersjonowanych katalogów wtyczek Jellyfin. Nie nadpisuj innych wtyczek ani katalogów danych.
5. Uruchom ponownie tylko Jellyfin. Sprawdź w panelu administratora wersję wtyczki, stronę główną, biblioteki z ograniczonym dostępem, wyszukiwanie, MAL i natywne odtwarzanie.

Ścieżki bibliotek anime mają być dostępne wewnątrz kontenera Jellyfin. Ustaw role i ścieżki bibliotek w panelu MisioFlixa; nie twórz dodatkowego portu ani serwera.

## Kopie i przywracanie

- Panel administratora „Kopie zapasowe MisioFlix” umożliwia tworzenie, pobranie i zaplanowanie przywrócenia kopii. Kopia zawiera dane MisioFlixa, konfigurację, oceny Jellyfin i bieżące archiwum MAL, nie pełną bazę Jellyfin ani multimedia.
- Przed przywróceniem użyj zgodnej wersji źródłowej kopii. Przywrócenie planuje się w panelu, a wykonuje podczas następnego restartu Jellyfin. Nie kasuj ręcznie danych, aby wymusić odtworzenie.
- Kopie zawierają prywatne dane i tokeny MAL, nie są przeznaczone do publicznego udostępniania. Zabezpiecz je również poza NAS-em.
- Archiwum MAL służy do odczytu i pobierania danych; nie importuj jego JSON-ów do MAL ani do katalogu wtyczek. Zapis listy MAL tylko po świadomym zatwierdzeniu użytkownika.
- W razie problemu z uruchomieniem zatrzymaj Jellyfin, wyłącz lub odłóż poza katalog wtyczek wyłącznie wadliwą wersję MisioFlix, przywróć zgodną zweryfikowaną wersję, uruchom ponownie i sprawdź logi. Nie usuwaj katalogu danych, bibliotek, NFO ani innych wtyczek.

Opis mechanizmu kopii: [changelog 0.4.187.0](CHANGELOG_v0.4.187_BACKUPY.md). Historyczne instrukcje są w [Git](https://github.com/kumblip/misioflix/tree/a30f4852e8d4daab3abd5ec4f7cc6a02e4f73f66).
