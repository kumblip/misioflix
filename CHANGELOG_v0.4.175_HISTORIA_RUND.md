# MisioFlix 0.4.175.0 — trwała historia i rundy oglądania

**Baza:** dostarczone działające źródła 0.4.173.0. ABI Jellyfin 12.4.0.0, .NET 10.

## Zmiany
- `MisioFlixWatchHistoryService`: odrębna trwała baza JSON, klucz użytkownik → produkcja; sesje/urządzenia są wyłącznie wskazówką do odrzucania powtórzonych zdarzeń.
- Rundy odtwarzania filmów i seriali, stan i historia odcinków oraz sezonów, liczniki pełnych ukończeń, pozycje w tickach i daty. Nowa runda po faktycznym rozpoczęciu wcześniej w pełni ukończonego tytułu. Native Played nie jest resetowane w celu utworzenia rundy. Natywny mechanizm NEXT zachowany.
- Różowe, złote i zielone ramki pierwszej rundy; zielono-różowe i zielono-złote przy powtórkach. Liczniki ×, również dla sezonów i odcinków. W anime osobna fioletowa obwódka sygnalizuje rozbieżność z dostępnymi danymi MAL.
- Import dostępnych danych MAL z cache i archiwum: liczba ukończeń może wzrosnąć, nie jest automatycznie obniżana. Powtórki MAL to ukończenia poza pierwszym; stosujemy maksimum znanej liczby, nie sumę (bez identyfikatorów zdarzeń nie da się bezpiecznie połączyć dwóch niepełnych historii). Import nie zmienia rozpoczętej lokalnej rundy. Przy pierwszej inicjalizacji, bez lokalnego postępu, pełne ukończenie MAL może ustanowić historyczny stan początkowy. Wielosezonowe anime importowane według jednoznacznych identyfikatorów NFO sezonów; nie kopiujemy automatycznie licznika pierwszego sezonu na cały serial.
- Brak automatycznego zapisu do MAL. Zachowano istniejący ręczny edytor MAL. Nierozliczone rozbieżności pozostają niezależne od numeru rundy; dla częściowego postępu uwzględniamy wiarygodne informacje o liczbie odcinków i fladze rewatching.
- Usuwanie z półki „Kontynuuj oglądanie” działa jako wykluczenie widoczności. Nie zeruje Jellyfin UserData ani historii MisioFlixa. Widok szczegółów może nadal kontynuować ukrytą rundę. Natywne pozycje są uzupełniane autoryzowanymi kandydatami z lokalnej rundy dla seriali już oznaczonych jako Played.
- Ręczne odznaczenie jako nieobejrzany zmienia bieżący stan, nie kasuje licznika; samo wielokrotne przełączanie statusu nie nalicza kolejnych ukończeń. Realne ponowne odtworzenie i ukończenie odcinka może zwiększyć jego licznik.

## Migracja, backup i ograniczenia
Historia istniejąca tylko jako Jellyfin Played pozwala bezpiecznie odtworzyć co najmniej jedno ukończenie, nie pełną liczbę dawnych rzeczywistych obejrzeń. Licznik Jellyfin PlayCount nie jest równoważny liczbie ukończonych rund. Dane początkowe są inicjalizowane przy odtwarzaniu lub imporcie MAL. Jeżeli wszystkie odcinki są Played i istnieje pozycja wznowienia, mechanizm przyjmuje, że rozpoczęto powtórkę. Niepełna historia może wymagać korekty ręcznej. 

Ścieżki względem `IApplicationPaths.DataPath`: `misioflix/watch-history.json`, `misioflix/watch-history.json.bak`, `misioflix/watch-history-backups/YYYY-MM-DD.json` (14 kopii dziennych). Dane są prywatne dla użytkowników; kopie należy zabezpieczyć wraz z danymi serwera. Nie dodano żadnych kont, kluczy ani danych z NAS-a. Zapis pliku podstawowego przez plik tymczasowy i atomową zamianę; błędna baza nie jest automatycznie nadpisywana pustym stanem. Zapis pozycji w trakcie odtwarzania przy zmianie co najmniej 15 s, na zatrzymaniu zawsze. Nagła utrata zasilania może utracić ostatnie sekundy postępu.

## Weryfikacja
- Utrzymywany zestaw Python i Node.js: 546 testów Python, 75 skryptów Node.js.
- Dodano testy strukturalne, test rzeczywistej logiki JS ramek i samodzielny harness .NET z testowymi kontraktami Jellyfin, który linkuje prawdziwy serwis historii (`dotnet run --project tests/watch-rounds/WatchRounds.csproj --configuration Release`). Harness i kompilacja DLL **nie zostały uruchomione lokalnie**, ponieważ SDK .NET i NuGet nie są dostępne. Obie akcje GitHub uruchomią harness przed kompilacją wtyczki. Harness nie zastępuje testu na rzeczywistym Jellyfin/NAS-ie.
- Zmieniono sześć historycznych asercji, które wymagały starego zachowania (anime wyłączone z lokalnych ramek, reset pozycji, zamrożony kod MAL, odcinki bez sezonów i niezależność dekoracji rating). Pozostałe testy zachowane.
- Nie zweryfikowano działania na żywym Jellyfinie, renderowania CSS w rzeczywistej przeglądarce ani synchronizacji z prawdziwym kontem MAL. Wersja jest kandydatem do wdrożenia testowego, nie potwierdzonym wydaniem STABLE.
