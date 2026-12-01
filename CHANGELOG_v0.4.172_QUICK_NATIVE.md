# 0.4.172.0 — poprawka przycisku pod plakatem

Baza: pełne źródła 166 z GitHuba + potwierdzona poprawka 170 + 171.
- Zamiast ukrytego proxy 171 widoczny przycisk odcinka ma własny natywny `emby-itemscontainer`, dokładne ID i pozycję wznowienia. Kliknięcie trafia do natywnej delegacji bez anulowania zdarzenia.
- Rozpoznawanie serwera jak w bibliotece, także przez `ConnectionManager.getCurrentServer()`. Odświeżenie tokena tego samego użytkownika nie blokuje kliknięcia. Weryfikacja rzeczywistej aktywnej strony, konta i serwera.
- Gdy brakuje natywnego kontenera albo identyfikatora serwera, przywracamy działającą ścieżkę 170 (szczegóły dokładnego odcinka i Play). Nie wysyłamy drugiej akcji po przekazaniu kliknięcia do kontenera.
- CSS tylko dla przycisku pod plakatem. Bez zmian w Home, bibliotekach, MAL, SIMKL i odtwarzaczu.

Testy: 630 Python, 85 Node.js; 4 scenariusze Chromium na odtworzonej strukturze DOM z symulowanym natywnym delegatem. Rzeczywisty player i kompilacja .NET wymagają potwierdzenia na instalacji użytkownika.
