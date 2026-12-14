<img src="src/PenShelf.App/Assets/penshelf.svg" width="96" alt="PenShelf icon">

# PenShelf

**English** | [Čeština](README.cs.md) | [Polski](README.pl.md)

A desktop app for managing books on the Albi talking pen ("Albi tužka"). A two-panel, Total Commander-like window shows the catalog of available books on the left and the content of the connected pen on the right.

![PenShelf with the book catalog on the left and the connected pen on the right](docs/images/screenshot-en.png)

> Unofficial project, not affiliated with Albi.

## Features

- **Catalog**: the books from [albi-katalog](https://github.com/TomOndrej/albi-katalog) (Czech, Polish and English editions) with covers, search, and a badge telling whether each book is on the selected pen (not on pen, older version, on pen, queued).
- **Pen**: detects connected pens (several at once), shows free space and the books on the pen, and pairs each file with the books of all catalogs, whichever is shown (current, older version, unknown, duplicate).
- **Upload**: downloads the book (verified by SHA-256, cached locally) and copies it to the pen with verification. Uploads run one after another in a queue.
- **Update and delete**: updating a book replaces its older version on the pen; deleting asks for confirmation. Every file removed from the pen is first saved to a verified local backup. It can be undone right away or restored from the Backups list for 30 days.
- **Filters**: search and clickable badge filters in both panels.
- Czech, English and Polish UI and the choice of the catalog, independent of each other, switchable while running and remembered; works offline with the cached catalogs.

## Installation

Windows 10 or 11, 64-bit. Download `TomOndrej.PenShelf-win-Setup.exe` from the [latest release](https://github.com/TomOndrej/PenShelf/releases/latest) and run it. It installs for the current user, without administrator rights; .NET is not needed.

The installer is not signed yet, so Windows may show "Windows protected your PC". If you downloaded it from the link above, choose **More info** and then **Run anyway**.

Uninstall it in Windows Settings > Apps. Your data, including the backups of books from the pen, stays in `%LOCALAPPDATA%\PenShelf`; delete that folder yourself if you no longer need it.

## Tech

- .NET 11, [Avalonia](https://avaloniaui.net/) 12 (Windows now, macOS and Linux later), CommunityToolkit.Mvvm
- `src/PenShelf.Core` – UI-independent logic (catalog and offline cache, pen detection, matching, transfers, backups)
- `src/PenShelf.App` – Avalonia UI
- `tests/PenShelf.Core.Tests` – unit tests of the core
- `tests/PenShelf.App.UnitTests` – unit tests of the app logic
- `tests/PenShelf.App.UiTests` – headless click tests of the main window (Avalonia.Headless)

## Running

```
dotnet run --project src/PenShelf.App            # last chosen language; first start: OS language, else English
dotnet run --project src/PenShelf.App -- --lang cs  # this run only
dotnet test                                       # all tests
```

The catalogs, covers, downloaded books and backups are kept in the per-user data folder (`%LOCALAPPDATA%\PenShelf` on Windows), so the app also works offline. `PENSHELF_CATALOG_URL` replaces the published catalogs with a single one from that URL.

## Diagnostics

The app writes a log to `%LOCALAPPDATA%\PenShelf\logs` (daily files, kept for a week; `--verbose` adds debug messages). Nothing from the log is sent anywhere. **Report a problem** in the About panel (the **?** button next to the catalog header), or the window shown after an unexpected error, lets you copy a problem report (app version, system, the error and the end of the log, with your profile folder hidden) and open a pre-filled [GitHub issue](https://github.com/TomOndrej/PenShelf/issues/new). Crash reports are also saved as `crash-*.txt` in the same folder.

At start the installed app asks GitHub whether there is a newer version. It downloads and installs one only after you click **Update** and confirm. The About panel shows the installed version and can check again at any time.

## Accessibility

PenShelf works with the keyboard alone, with Narrator, in high contrast and zoomed up to 200 % (target: WCAG 2.2 AA / EN 301 549). Keyboard shortcuts, known limitations and the rules for contributors are in [docs/accessibility.md](docs/accessibility.md).

## License

[MIT](LICENSE)
