# Wdrożenie 0.4.244.0

1. Zastąp źródła repozytorium zawartością tego ZIP (z zachowaniem `.git`). Wersja w `meta.json` i csproj jest zsynchronizowana. Nie dodawaj ręcznie wpisu do manifestu z nieistniejącym ZIP/DLL.
2. Wykonaj commit i push na `main`. Dotychczasowy workflow GitHub Actions testuje, kompiluje dla Jellyfin 12.4, pakuje DLL i publikuje wydanie.
3. Po pomyślnym wydaniu zaktualizuj wtyczkę w Jellyfin, zrestartuj serwer i przeładuj Web, aby pobrać skrypty nowej wersji.
4. Panel administracyjny → MisioFlix → Diagnostyka wydajności → Rozpocznij diagnostykę. Sprawdź, czy status i pasek potwierdzają nagrywanie; następnie korzystaj normalnie z Home, bibliotek, popoutów i odtwarzania.
5. Kliknij „Zakończ i pobierz raport” i przekaż plik `MisioFlix-diagnostics.json`. Nie ma potrzeby ręcznego uruchamiania poleceń konsoli. Jeśli raport jest częściowy, zawiera powód i zebrane dane; można ponowić pełny eksport po odzyskaniu połączenia.

Uwaga: pomiary serwera są globalne. Włączenie nie zeruje już włączonego serwera; „Wyzeruj” pozwala zacząć nowy pomiar, „Wyłącz i wyczyść” usuwa wyniki. Nie używaj czyszczenia przed pobraniem raportu.
