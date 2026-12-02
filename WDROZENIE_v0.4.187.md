# Wdrożenie 0.4.187.0

1. Zabezpiecz ręcznie aktualny katalog danych Jellyfin i jego konfigurację przed pierwszą instalacją 187; stara wersja 186 nie ma nowego zabezpieczenia aktualizacji.
2. Rozpakuj poprawkę do katalogu głównego projektu 0.4.186.0, nadpisując pliki. Zachowaj istniejący hotfix CI 185.
3. Uruchom GitHub Actions, w tym testy i kompilację DLL. Po poprawnym buildzie zainstaluj wersję 187 przez standardowy katalog Jellyfin i zrestartuj serwer.
4. W ustawieniach MisioFlixa otwórz „Kopie zapasowe MisioFlix” i wybierz „Utwórz kopię”. Pobierz ZIP, sprawdź jego manifest i dane (nie udostępniaj tokenów). Po około minucie od uruchomienia serwera powinien również ruszyć pierwszy automatyczny backup.
5. Lokalizacja: `IApplicationPaths.DataPath/misioflix/backups/full/`. W kontenerze Jellyfin rzeczywista ścieżka zależy od montowania wolumenu. Każdy ZIP zawiera numer wersji; kopia przed aktualizacją ma także numer docelowy. Zachowaj katalog backupów poza NAS-em.
6. Przywracaj wyłącznie na zgodnej wersji źródłowej. Przycisk „Przywróć” planuje operację; dopiero restart Jellyfin ją wykonuje. Przed przywróceniem tworzona jest kopia bezpieczeństwa. Testuj przywrócenie na zapasowej instalacji przed użyciem na głównym serwerze.

Uwaga: automatyczne zabezpieczenie instalacji działa od 187 dla przycisku w panelu MisioFlixa. Przy ręcznej podmianie DLL lub instalacji bez użycia tego przycisku najpierw wykonaj ręczną kopię. Backup nie zastępuje pełnego backupu Jellyfin ani kopii NAS. Obejmuje osobiste oceny, a nie wszystkie dane natywne Jellyfin. Nie należy resetować istniejącej bazy.
