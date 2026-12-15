# Budowanie i publikacja MisioFlixa dla Jellyfin 12.4

## Aktualizacja przez GitHub — jedno wgranie źródeł

1. Wypakuj ZIP z poprawką. Na aktualnej gałęzi `main` repozytorium MisioFlix nadpisz wszystkie pliki z paczki, zachowując ścieżki, także ukryty katalog `.github/workflows/`.
2. Zatwierdź i wyślij wszystkie pliki razem w jednym commicie na `main`. Nie przesyłaj samego ZIP-a jako pliku do repozytorium — GitHub nie rozpakowuje go do źródeł. Numer `meta.json` i wersje w `.csproj` muszą być zgodne.
3. GitHub Actions automatycznie uruchomi „MisioFlix - opublikuj wydanie dla Jellyfin”. Nie trzeba ręcznie wpisywać `PUBLIKUJ`. Workflow build nadal wykonuje niezależny build kontrolny. Na gałęzi roboczej `4.168-ulepszanie` push uruchamia wyłącznie build, testy i artefakt, nie publikację. Nie scalaj zmian do `main` bez zgody właściciela.
4. Gdy testy i kompilacja przejdą, pojawi się GitHub Release `v<version>` z ZIP-em instalacyjnym, MD5 i SHA-256. Workflow uzupełni manifest repozytorium Jellyfin.
5. W razie błędu sprawdź log Actions. Możesz ponowić nieudany workflow lub uruchomić go ręcznie dla `main` z `PUBLIKUJ`. Ponowienie nie zwiększa wersji i nie nadpisuje istniejących wydań. Jeśli release już powstał, ale zapis manifestu się nie udał, ponowienie spróbuje użyć jego oryginalnej paczki. Szkic release lub manifest bez tagu wymaga ręcznego sprawdzenia.

Warunki: GitHub Actions musi być włączone, a polityka repozytorium musi pozwalać `GITHUB_TOKEN` z `contents: write` na utworzenie release i push manifestu na `main`. Nie wyłączaj zabezpieczeń gałęzi tylko po to, aby przepchnąć błąd; w razie blokady sprawdź reguły repozytorium. Nie potrzeba własnego PAT. Nie wrzucaj haseł, tokenów ani plików `.env`.

Nowa wersja jest publikowana tylko wtedy, gdy numer z `meta.json` nie był wcześniej wydany. Zwykłe commity z już opublikowanym numerem nie tworzą kolejnego release. Przywrócenie starego kodu nie publikuje go pod automatycznie podniesionym numerem. Numer nowego wydania jest ustalany w kolejnej poprawce.

Automatyczna publikacja GitHub nie oznacza automatycznej instalacji na NAS ani oznaczenia wersji jako stabilnej.

## Lokalna kompilacja (SDK .NET 10)

```bash
python3 tools/sync_version.py
dotnet publish src/Jellyfin.Plugin.MisioFlix/Jellyfin.Plugin.MisioFlix.csproj -c Release -o build/publish
python3 tools/package.py
```

W ZIP-ie instalacyjnym są `Jellyfin.Plugin.MisioFlix.dll` i `meta.json` w katalogu głównym. Kompilacja nie jest potrzebna na NAS-ie.
