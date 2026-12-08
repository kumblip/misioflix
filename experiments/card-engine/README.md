# Card engine laboratory – MisioFlix 0.4.260.0

**Nie jest ładowany ani osadzany w wtyczce.** Moduły pod `experiments/` są kodem eksperymentalnym, a nie aktywnym rendererem. Wtyczka nadal korzysta z istniejącego HTML/SVG i CSS. Kod bazowy kompozytora/Workera/cache pochodzi z eksperymentu 247; nowy adapter wiąże go z aktualną personalizacją i pomiarami odniesienia.

## Kontrakt adaptera

- `MisioFlixAppearance.renderContext(category)` zwraca kopię faktycznie wyliczonych ustawień i wymiarów bieżącej klasy widoku, gotowość dla bieżącej sesji i DPR. Nie zmienia szablonów ani ich przechowywania. Nie należy traktować tego jako mechanizmu autoryzacji.
- `bindAppearance` uwzględnia wszystkie wartości, kategorię, klasę widoku, DPR, wymiary, rewizje fontów i stylów. To nie jest samo ID szablonu. `referenceGeometry` odczytuje geometrię istniejących elementów.
- `AppearanceBoundLab` wymaga przekazanego przez hosta autoryzowanego modelu (sprawdzenie przed i po odczycie cache), poprawnej rewizji wszystkich danych, poleceń rysowania i zakresu serwer/użytkownik. Nie wolno używać tokenów jako zakresu/rewizji. Maksymalnie dwa zgłoszenia równocześnie, pamięć Blob 16 MiB, anulowanie po zmianie wyglądu/statusu/adresu. Po zmianie konta porzuć cały runtime; nie wyświetlaj starych grafik. Nie ma połączenia z produkcyjnym API. W szczególności nie zapisywać rzeczywistych danych użytkownika przed zweryfikowaniem uprawnień, unieważnienia, czyszczenia i polityki prywatności.
- `captureStaticCandidate` jest ograniczonym adapterem audytu: mierzy aktualny kafelek i komponuje część tła, plakatu testowego PNG i tekstu. Nie implementuje kompletnego CSS, dynamicznych ramek, wszystkich SVG, focus/hover, zawijania i animacji. Nie pobiera rzeczywistych adresów plakatów. Wynik zawsze oznaczony `parityVerified:false`.
- `WorkerCompositor` wykorzystuje OffscreenCanvas w Workerze; przy braku możliwości ma awaryjny Canvas. `PersistentBitmapCache` ma limit 64 MiB i TTL 7 dni; prawdziwa trwałość na origin Jellyfin nie jest potwierdzona. Nie jest aktywny w produkcji.

## Testy

`node tests/current/card_lab_260.cjs`: 20 kombinacji (5 powierzchni × 4 klasy widoku), niezależność kluczy, zmiana rozmiarów i opcji, DPR, autoryzacja, anulowanie.

`python tools/test_card_lab_260_isolated.py`: rzeczywisty klasyczny Worker w Chromium z kodem w Blob, 20 grafik PNG 200×300 (DPR 1,25), 20 odpowiedzi Workera; kontrolowany test ponownego użycia w symulowanym magazynie i odmowy dostępu. Nie jest pomiarem wydajności rzeczywistej biblioteki.

`python tools/test_card_parity_260_browser.py`: rzeczywisty renderer HTML z aktualnym CSS, 20 kontekstów z niestandardowymi ustawieniami (115%, ukryty opis, ramka 130%, orientacja pozioma tam, gdzie dozwolona). Wytworzone PNG z Workera porównano pikselowo z ekranem HTML. **Wszystkie 20 porównań ujawniło różnice.** To wynik audytu, a nie zaliczona zgodność wyglądu. Obecne ograniczenia są powodem niewłączenia grafiki w produkcji.

`python tools/test_card_lab_260_browser.py`: próba modułowego Workera i prawdziwego IndexedDB na izolowanym origin HTTP. Środowisko testowe zablokowało nawigację `ERR_BLOCKED_BY_ADMINISTRATOR`. Test do wykonania w przeglądarce z dozwolonym origin, nie oznaczony jako zaliczony.

Kolejne etapy: dokładny adapter warstw i wszystkich opcji, identyczne fonty, clipping, ramki, animacje i interakcje, wiarygodna autoryzacja/rewizje, test trwałego zapisu, porównania na prawdziwych kartach. Nie włączać zamiennika HTML bez potwierdzenia zgodności.

## 0.4.261 — statyczna warstwa plakatu (laboratorium)

`static-layer.mjs` przygotowuje wyłącznie statyczny, wyśrodkowany plakat
(`object-fit: cover`, `object-position: 50% 50%`) z dostarczonego przez host
Blob. Ustawienia pięciu powierzchni, klas widoków, DPR, wymiary, rewizje
motywu i fontów oraz potwierdzona rewizja plakatu uczestniczą w kluczu.
Dynamiczne ramki, flagi, tytuły, animacje i przyciski pozostają osobnym DOM.
Nie należy zastępować produkcyjnych elementów `<img>` tym wynikiem bez
weryfikacji zgodności i integracji z istniejącą obsługą plakatów.

Cache RAM 16 MiB, osobna baza IndexedDB 64 MiB/7 dni (wyłącznie po
autoryzacji przed i po odczycie). W testach Worker generuje PNG z Blob bez
adresu sieciowego; trafienie cache nie wywołuje `readPoster`. Brak
produkcyjnego hosta autoryzacji, brak potwierdzonej równoważności wyglądu
oraz rzeczywistej trwałości IndexedDB w środowisku testowym. Kod nie jest
ładowany przez wtyczkę. Test w Chromium używa syntetycznego obrazu i
symulowanego magazynu, nie prawdziwych plakatów Jellyfina.
