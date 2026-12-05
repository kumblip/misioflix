# MisioFlix 0.4.246.0 — poprawka popoutów i dekorowania bibliotek

Aktualizacja źródłowa względem 0.4.245.0-preview (wersja widoczna w raporcie jako 0.4.245.0). Numer zwiększono, ponieważ workflow publikacji nie nadpisuje wydanej wersji.

## Zmiany
- Siatki popoutów bibliotek i propozycji nie kurczą się w pionie razem z kontenerem flex. Rzędy zachowują wysokość wynikającą z kafelków, a przewijanie pozostaje w istniejącym kontenerze.
- Rozdzielono odczyty geometrii przycisków informacji od zapisów ich położenia. Usunięto część zbędnych zapisów niezmienionych atrybutów kart i metadanych. Nie zmieniono obsługi kliknięć, reguł ramek ani algorytmów pobierania danych.
- Podczas otwartego popoutu nie uruchamiamy pełnego przebiegu oznaczania natywnych kart i ich rejestracji w IntersectionObserver; ponowny przebieg planujemy po zamknięciu. Skan flag i lokalnego statusu ograniczamy do listingu, gdy jest otwarty.

## Weryfikacja
- 615 utrzymywanych testów Python oraz 128 skryptów testowych Node.js: zaliczone. Pięć testów statycznych dostosowano do zmienionej implementacji.
- Chromium: 300 kart w obu rodzajach popoutów, cztery rozmiary ekranu, brak nakładania. Stary CSS w tym samym syntetycznym scenariuszu desktop wykazał nakładanie.
- Chromium: istniejący test paginacji popoutów, ponawiania po błędzie, zamknięcia i odrzucenia spóźnionej odpowiedzi: zaliczony na czterech rozmiarach.
- Chromium: istniejący test układu pięciu powierzchni i edytora personalizacji: zaliczony na czterech rozmiarach.
- Chromium: 711 syntetycznych natywnych kart, poprawne położenie wszystkich przycisków informacji oraz identyfikator klikniętej ostatniej karty. Pojedynczy przebieg porównawczy pierwszego dekorowania: około 1061 ms przed, 273 ms po; drugi przebieg około 18 ms przed, 33 ms po. To nie jest benchmark działającego Jellyfina.

## Ograniczenia
- Brak SDK .NET 10 i działającego serwera użytkownika: kompilacja DLL, rzeczywiste czasy przewijania i pełne porównanie wizualne wymagają weryfikacji po instalacji.
- Nie jest to ukończony Card Engine. Pełne skany nie zostały wszędzie wyeliminowane; nie dodano wirtualizacji, trwałego cache bibliotek ani nowej kompozycji graficznej. Nie zmieniono kosztownych operacji serwerowych.
