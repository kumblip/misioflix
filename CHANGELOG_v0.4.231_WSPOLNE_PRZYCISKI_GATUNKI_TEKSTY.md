# MisioFlix 0.4.231.0 — etap 3 przebudowy

- Rozszerzenie załadowanego już modułu `marks.js`: wspólne generatory przycisku Play, ikony Play, kontrolki informacji, listy i znaczników gatunków oraz formatowania tytułu/opisu.
- Home, biblioteki natywne, podgląd, Do obejrzenia i Oglądaj dalej używają tych generatorów, zachowując istniejące klasy i różne układy. Szybkie odtwarzanie szczegółów korzysta ze wspólnego generatora ikony z własnym wariantem.
- Wspólne reguły CSS trójkąta Play, bazowego wyglądu standardowego i, ułożenia gatunków i ograniczania liczby linii opisów. Pozostawiono kontekstowe wymiary, pozycjonowanie i reguły nadpisujące.
- Bez zmiany natywnego delegowania odtwarzania, blokady podwójnego kliknięcia, wznawiania, identyfikatorów Jellyfin, historii, szablonów i źródeł metadanych.
- Listy gatunków anime i filmów/seriali pozostają rozdzielone. Po odświeżeniu usunięty gatunek nie jest reklamowany jako dostępny; wcześniej aktywny filtr zachowuje działanie i jest opisany w podsumowaniu (można go wyczyścić resetem filtrów).
- Weryfikacja: 615 testów Python, 119 skryptów Node.js, w tym nowy `shared_controls_231.cjs`; rzeczywiste funkcje renderujące w Chromium w czterech widokach z testowym API (`test_controls_231_browser.py`, `test_marks_230_browser.py`). Nie uruchomiono kompilacji .NET ani rzeczywistego Jellyfina.
- Kolejny etap: wspólny komponent plakatu i kafelka. Historyczne kontekstowe reguły i natywne adaptery pozostają w tej wersji.
