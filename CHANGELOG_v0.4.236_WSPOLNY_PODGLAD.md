# MisioFlix 0.4.236.0 — etap 8: wspólne komponenty podglądu

- Podgląd czterech kategorii Home korzysta z renderCard w trybie tylko do odczytu. Nie tworzy prawdziwych identyfikatorów, odnośników ani akcji odtwarzania.
- Podgląd bibliotek używa reprezentatywnego natywnego szkieletu karty Jellyfina oraz tego samego adaptera nativePosterContent co client.js. Układ natywny zachowuje oryginalną strukturę w rzeczywistych bibliotekach.
- Wspólny generator przycisków sortowania i strzałek. Przykładowe dane obejmują MAL, Jellyfin, kolekcje, flagi, stany oglądania, licznik Play i obrys MAL.
- Wspólne reguły wymiarów i tekstów dla rzeczywistych kart natywnych i ich podglądu. Domyślna widoczność rodzaju produkcji i strzałek w pięciu kategoriach jest zgodna z ustawieniami personalizacji (wcześniej starsze reguły mogły je ukryć na telefonie).
- Szerokość popoutu jest procentem dostępnej szerokości bazowej (maks. 1540 px przy 100%), a nie stałych 1200 px. Ograniczona do szerokości okna. W podglądzie zmienia się zawartość w obrębie stałej ramki urządzenia.
- Próbki nie są czyszczone przez reset lokalnej historii oglądania. Pozostałe wartości szablonów, format zapisu, filtry i akcje Jellyfina bez zmian.

Testy: 615 Python, 123 skrypty Node.js. Chromium: cztery widoki, pięć kategorii, wspólny adapter natywny, proporcje, skalowanie i widoczność liczników, podgląd szerokości popoutu, izolacja przed zapisem, zachowanie zmian po przełączeniu kategorii, wspólne ikony i testy responsywności. Dostosowano testy statyczne do przeniesionej implementacji. Testy korzystają z lokalnych fixture i testowego API, nie z serwera Jellyfin. Brak lokalnej kompilacji .NET.

Ograniczenia: natywny szkielet jest reprezentatywny, nie jest żywą kartą React Jellyfina. Nie gwarantuje pikselowej zgodności ze wszystkimi regułami zależnymi od trasy i rozdzielczości. Nagłówek przykładowej biblioteki nie zastępuje natywnego nagłówka nawigacji Jellyfina; starsze kontekstowe style pozostają do dalszego uporządkowania.
