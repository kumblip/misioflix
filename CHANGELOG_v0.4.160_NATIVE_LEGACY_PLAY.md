# 0.4.160.0 – native Play / Resume: legacy webcomponents

Na bazie 0.4.159.0 POPRAWKA PLAY. Tworzenie elementów zgodnie z HTML natywnej strony oraz obsługa dwóch podpisów createElement. Rozpoznanie komponentów z cyklem attachedCallback/detachedCallback niezależnie od rejestru customElements. Osobny Play nie przekierowuje już awaryjnie na szczegóły; brak zgodnego kontenera daje komunikat. Plakat i tytuł nadal otwierają szczegóły. Brak zmian CSS, katalogu, MAL/SIMKL i odtwarzacza.

Testy lokalne: 624 Python, 83 skrypty Node.js (w tym symulacja legacy i braku obsługi). Nie zweryfikowano kompilacji .NET ani rzeczywistego uruchomienia odtwarzania w Jellyfin 12.4. Testy symulują handler, nie są testem integracyjnym rzeczywistej przeglądarki.
