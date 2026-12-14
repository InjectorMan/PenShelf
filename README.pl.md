<img src="src/PenShelf.App/Assets/penshelf.svg" width="96" alt="Ikona PenShelf">

# PenShelf

[English](README.md) | [Čeština](README.cs.md) | **Polski**

Aplikacja komputerowa do zarządzania książkami w mówiącym piórze Albik. Dwupanelowe okno w stylu Total Commandera pokazuje po lewej katalog dostępnych książek, a po prawej zawartość podłączonego pióra.

![PenShelf z katalogiem książek po lewej i podłączonym piórem po prawej](docs/images/screenshot-pl.png)

> Projekt nieoficjalny, niezwiązany z firmą Albi.

## Funkcje

- **Katalog**: książki z [albi-katalog](https://github.com/TomOndrej/albi-katalog) (wydania czeskie, polskie i angielskie) z okładkami, wyszukiwaniem i etykietą informującą, czy książka jest w wybranym piórze (brak w piórze, starsza wersja, w piórze, w kolejce).
- **Pióro**: wykrywa podłączone pióra (także kilka naraz), pokazuje wolne miejsce i książki w piórze oraz dopasowuje każdy plik do książek ze wszystkich katalogów, niezależnie od tego, który jest wyświetlany (aktualny, starsza wersja, nieznany, duplikat).
- **Wgrywanie**: pobiera książkę (sprawdzaną za pomocą SHA-256 i zapisywaną na komputerze) i kopiuje ją do pióra z weryfikacją. Książki są wgrywane kolejno, jedna po drugiej.
- **Aktualizacja i usuwanie**: aktualizacja zastępuje starszą wersję książki w piórze, a usunięcie wymaga potwierdzenia. Każdy plik usuwany z pióra jest najpierw zapisywany na komputerze jako sprawdzona kopia zapasowa. Operację można od razu cofnąć albo przez 30 dni przywrócić plik w oknie Kopie zapasowe.
- **Filtry**: wyszukiwanie i klikalne etykiety w obu panelach.
- Interfejs po czesku, angielsku i polsku oraz wybór katalogu: jedno i drugie można niezależnie przełączać w trakcie działania, a aplikacja zapamiętuje wybór. Dzięki zapisanym katalogom działa też offline.

## Instalacja

Windows 10 lub 11, 64-bitowy. Pobierz `TomOndrej.PenShelf-win-Setup.exe` z [najnowszego wydania](https://github.com/TomOndrej/PenShelf/releases/latest) i uruchom go. Aplikacja instaluje się tylko dla bieżącego użytkownika, bez uprawnień administratora, i nie wymaga .NET.

Instalator nie jest jeszcze podpisany, dlatego system może wyświetlić okno „System Windows ochronił ten komputer”. Jeśli plik pochodzi z powyższego linku, wybierz **Więcej informacji**, a następnie **Uruchom mimo to**.

Aplikację odinstalujesz w Ustawieniach systemu Windows > Aplikacje. Twoje dane, w tym kopie zapasowe książek z pióra, pozostaną w `%LOCALAPPDATA%\PenShelf`; jeśli nie są już potrzebne, usuń ten folder samodzielnie.

## Technologie

- .NET 11, [Avalonia](https://avaloniaui.net/) 12 (na razie Windows, później macOS i Linux), CommunityToolkit.Mvvm
- `src/PenShelf.Core`: logika niezależna od interfejsu (katalog i jego kopia offline, wykrywanie pióra, dopasowywanie, przesyłanie, kopie zapasowe)
- `src/PenShelf.App`: interfejs w Avalonii
- `tests/PenShelf.Core.Tests`: testy jednostkowe części Core
- `tests/PenShelf.App.UnitTests`: testy jednostkowe logiki aplikacji
- `tests/PenShelf.App.UiTests`: testy klikania w głównym oknie bez wyświetlania go (Avalonia.Headless)

## Uruchamianie

```
dotnet run --project src/PenShelf.App            # ostatnio wybrany język; pierwsze uruchomienie: język systemu, w innym razie angielski
dotnet run --project src/PenShelf.App -- --lang pl  # tylko to uruchomienie
dotnet test                                       # wszystkie testy
```

Katalogi, okładki, pobrane książki i kopie zapasowe są przechowywane w folderze danych użytkownika (`%LOCALAPPDATA%\PenShelf` w systemie Windows), dlatego aplikacja działa też offline. Zmienna `PENSHELF_CATALOG_URL` zastępuje dostępne katalogi jednym, pobieranym z podanego adresu.

## Diagnostyka

Aplikacja zapisuje dziennik w `%LOCALAPPDATA%\PenShelf\logs` (pliki dzienne, przechowywane przez tydzień; `--verbose` dodaje komunikaty debugowania). Nic z dziennika nie jest nigdzie wysyłane. Przycisk **Zgłoś problem** w panelu O aplikacji (otwiera go **?** obok nagłówka katalogu) albo okno wyświetlane po nieoczekiwanym błędzie pozwala skopiować raport o problemie (wersja aplikacji, system, błąd i końcówka dziennika, z ukrytą ścieżką folderu użytkownika) i otworzyć wstępnie wypełnione [zgłoszenie na GitHubie](https://github.com/TomOndrej/PenShelf/issues/new). Raporty o awariach są też zapisywane jako `crash-*.txt` w tym samym folderze.

Po uruchomieniu zainstalowana aplikacja sprawdza na GitHubie, czy jest nowsza wersja. Pobiera ją i instaluje dopiero po kliknięciu **Zaktualizuj** i potwierdzeniu. Panel O aplikacji pokazuje zainstalowaną wersję i pozwala w każdej chwili ponownie sprawdzić aktualizacje.

## Dostępność

PenShelf można obsługiwać samą klawiaturą, z Narratorem, w trybie wysokiego kontrastu i w powiększeniu do 200% (cel: WCAG 2.2 AA / EN 301 549). Skróty klawiszowe, znane ograniczenia i zasady dla współtwórców opisuje [docs/accessibility.md](docs/accessibility.md) (po angielsku).

## Licencja

[MIT](LICENSE)
