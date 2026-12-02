# MisioFlix 0.4.189.0 — flagi i odtwarzanie z podglądu

- Oglądaj dalej: flagi PL/ENG w poziomym rzędzie obok przycisku informacji, bez zasłaniania plakatu. Zachowany identyfikator konkretnego odcinka/filmu i istniejące rozpoznawanie języków.
- Podgląd „i”: przycisk „▶ Oglądaj” przed „Otwórz” i „Zamknij”, dla filmów, seriali, sezonów i odcinków. Odczyt aktualnego postępu tylko po kliknięciu; użycie natywnego mechanizmu Resume z ID odcinka i pozycją z rundy, a jeśli brak lokalnego następnego odcinka, natywne Resume folderu. Brak przycisku dla kolekcji. Bez zmian bazy danych.
- Przy nieudanym uruchomieniu pozostaje podgląd i komunikat błędu. Zmiana użytkownika, trasy lub zamknięcie podglądu anuluje uruchomienie.
- Weryfikacja: 575 testów Python, 85 skryptów Node.js; układ flag i przycisków sprawdzony w Chromium przy 1280, 390 i 320 px na odtworzonym HTML. Kompilacja .NET i rzeczywisty player Jellyfin na NAS-ie niezweryfikowane.

Instalacja: rozpakować do głównego katalogu wersji 0.4.188.0, nadpisać pliki, wykonać build. Nie usuwać danych ani plików projektu.
