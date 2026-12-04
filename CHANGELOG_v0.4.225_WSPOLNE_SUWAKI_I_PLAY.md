# MisioFlix 0.4.225.0 – wspólne suwaki i licznik w Play

- Jeden suwak wielkości dla sezonów, odcinków, oceny Jellyfin i oceny MAL. Każde oznaczenie ma osobny przełącznik widoczności.
- Jeden trójstanowy przełącznik: pełne obejrzenia → ponowne obejrzenia → wyłączone → pełne obejrzenia. Domyślnie pełne obejrzenia. W pięciu kategoriach personalizacji licznik znajduje się wewnątrz Play, wraz z ikoną odtwarzania; jego wielkość zależy od tego samego suwaka. Brak licznika przy zerze, bez zmiany historii i mechanizmu odtwarzania. Ukrycie Play ukrywa także licznik.
- Jeden suwak dla sortowania i strzałek. Widoczność nadal ustawiana osobno.
- Migracja starszych szablonów: przy różnych dawnych rozmiarach zachowujemy pierwszą jawnie zapisaną wartość z kolejności sezony, odcinki, ocena Jellyfin, ocena MAL; w nawigacji najpierw sortowanie, następnie strzałki. Nowa wspólna wartość ma pierwszeństwo. Widoczności i pozostałe ustawienia pozostają zachowane. Gdy oba dawne liczniki były widoczne, nowy tryb wybiera pełne obejrzenia. Historia obejrzeń nie jest modyfikowana.
- Paczka obejmuje również komplet 0.4.224.0 (języki, odstępy, nagłówki, suwaki 1%, poprzednie poprawki personalizacji).
- Testy: 615 Python, 115 Node.js; Chromium w czterech widokach, z testowym API i przykładowymi danymi. Nie zweryfikowano kompilacji .NET ani działania na rzeczywistym serwerze Jellyfin.

- Wspólny rozmiar liczników obejmuje także kolekcję; osobny przełącznik widoczności. Starszy rozmiar kolekcji jest używany tylko wtedy, gdy nie zapisano wcześniej wspólnej skali ani pozostałych rozmiarów liczników.
- Podgląd pokazuje przykładowe oceny MAL (9, łapka) i Jellyfin (8, łapka) na odpowiednich kafelkach; przykładowe plakaty nie są identyfikowane jako rzeczywiste pozycje przez synchronizację danych.
