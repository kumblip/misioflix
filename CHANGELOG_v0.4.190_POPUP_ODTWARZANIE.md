# MisioFlix 0.4.190.0 — naprawa odtwarzania z podglądu

- Przycisk Oglądaj jest rzeczywistym przyciskiem natywnego `emby-itemscontainer`, zamontowanym w widocznym oknie informacji. Kliknięcie użytkownika trafia do natywnej obsługi Jellyfin. Nie tworzymy w tym widoku ukrytego elementu i nie wywołujemy sztucznego `.click()` po asynchronicznym odczycie.
- Przy otwarciu podglądu przygotowujemy dane wyłącznie wybranej produkcji. Przycisk jest nieaktywny do chwili ustalenia celu; stan lokalnej rundy i jej pozycja mają pierwszeństwo. W razie braku kolejnego odcinka używamy dostępnego Resume/NextUp dla wybranego serialu lub natywnego odtwarzania folderu. Kolekcje nie mają przycisku Oglądaj.
- Zamykanie podglądu nie jest uznawane za potwierdzenie odtwarzania. Zmiana widoku/konta anuluje oczekujące przygotowanie. Jeżeli natywny klik nie został obsłużony lub odtwarzanie nie przechodzi do nowego widoku, użytkownik otrzymuje komunikat; brak automatycznego podwójnego uruchomienia. Gdy nie ma gotowego natywnego kontenera, używany jest dotychczasowy pomocniczy mechanizm natywnego przycisku w szczegółach (wtedy pozycję ustala Jellyfin).
- Naprawiono niekompletną końcową krzywą `c` SVG łapki (błąd `Expected number`).
- Flagi poziome w Oglądaj dalej, historia, MAL, oceny, backupy oraz pozostałe mechanizmy odtwarzania pozostają bez zmian.

## Weryfikacja
- 575 testów Python, 85 skryptów Node.js.
- Chromium: rzeczywisty zaufany klik przeglądarkowy w zamontowanym kontenerze testowym, szerokości 320/390/1280 px, właściwy identyfikator odcinka i pozycja, brak błędów SVG. Kontener testowy symuluje delegowanie natywnego kliknięcia; nie jest serwerem Jellyfin.
- Kompilacja .NET i rzeczywiste odtwarzanie z Jellyfin Enhanced na NAS-ie nie zostały wykonane.

## Instalacja
Nałożyć pliki na wersję 0.4.189.0 i uruchomić build. Po instalacji i restarcie odświeżyć przeglądarkę (Ctrl+F5). Nie usuwać ani nie resetować bazy historii.
