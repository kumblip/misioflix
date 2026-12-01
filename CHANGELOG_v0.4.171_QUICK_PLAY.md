# MisioFlix 0.4.171.0

Baza: 166 STABLE + potwierdzona poprawka 170.

- Przycisk szybkiego odtwarzania na stronie serialu/sezonu uruchamia konkretny odcinek przez natywną akcję Resume, bez przechodzenia do szczegółów odcinka.
- Zachowanie pozycji wznowienia; NextUp i pierwszy odcinek od zera.
- Współdzielenie istniejącego mechanizmu Home. Gdy moduł Home jest wyłączony, lokalny odpowiednik natywnego mostka. Brak przekierowania przy niedostępnym mechanizmie.
- Ochrona przed powtórnym kliknięciem i nieaktualną sesją/stroną.
- Bez zmian w nakładkach bibliotek, Home, MAL, SIMKL i backendzie.

Testy lokalne: 630 Python, 85 skryptów Node.js (w tym nowy test szybkiego odtwarzania na symulowanej strukturze DOM). Kompilacja .NET i rzeczywiste odtwarzanie na Jellyfinie wymagają potwierdzenia.
