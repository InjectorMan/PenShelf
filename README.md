<img src="src/PenShelf.App/Assets/penshelf.svg" width="96" alt="PenShelf icon">

# PenShelf

**English** | [Čeština](README.cs.md) | [Polski](README.pl.md)

A desktop app for managing books on the Albi talking pen ("Albi tužka"). It shows the available books as a library of covers, what is on the connected pen, and also your own sounds for the recordable stickers.

![The library of PenShelf with a connected pen](docs/images/screenshot-en.png)

> Unofficial project, not affiliated with Albi.

## Features

- **Catalog**: the books from [albi-katalog](https://github.com/TomOndrej/albi-katalog) (Czech, Polish and English editions) with covers, search, and one button on each card for what can be done with it: upload, update, or delete from the pen. The card also shows the progress.
- **Pen**: detects connected pens (several at once), shows free space and the books on the pen, and pairs each file with the books of all catalogs, whichever is shown (current, older version, unknown, duplicate).
- **Upload**: downloads the book (verified by SHA-256, cached locally until it has not been used for 30 days) and copies it to the pen with verification. Uploads run one after another in a queue, shown as a stack of cards that opens into a list; while the pen is busy with one book, the next one is already being downloaded. What fails, for example because of a loose cable, stays on screen and can be tried again with one click.
- **Update and delete**: updating a book, or all of them at once, replaces its older version on the pen; deleting asks for confirmation. Every file removed from the pen is first saved to a verified local backup. It can be undone right away or restored from the Backups list for 30 days.
- **My sounds** (Windows and macOS): record a sound with the microphone or take one from a file, and put it on one of the stickers REC301–REC408 or among the MP3 songs. For a sticker the app makes it loud enough, converts it and keeps its name inside the file; an MP3 goes among the songs as it is, only without its tags and under a short file name. On macOS making an MP3 needs [ffmpeg](https://ffmpeg.org/); on Windows nothing more is needed. On Linux the page is hidden.
- **Filters**: search and clickable filters on the pages with books.
- **Eject**: the pen can be ejected right in the app (Windows and macOS).
- **Keyboard**: everything can be done without a mouse; on macOS the usual ⌘ shortcuts are in the menu bar.
- Czech, English and Polish UI and the choice of the catalog, independent of each other, switchable while running and remembered; works offline with the cached catalogs.

## Installation

Windows 10 or 11, 64-bit. Download `TomOndrej.PenShelf-win-Setup.exe` from the [latest release](https://github.com/TomOndrej/PenShelf/releases/latest) and run it. It installs for the current user, without administrator rights; .NET is not needed.

The installer is not signed yet, so Windows may show "Windows protected your PC". If you downloaded it from the link above, choose **More info** and then **Run anyway**.

Uninstall it in Windows Settings > Apps. Your data, including the backups of books and sounds from the pen, stays in `%LOCALAPPDATA%\PenShelf`; delete that folder yourself if you no longer need it.

## Tech

- .NET 11, [Avalonia](https://avaloniaui.net/) 12 (the installer is for Windows; on macOS and Linux the app runs from source), CommunityToolkit.Mvvm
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

The app writes a log to `%LOCALAPPDATA%\PenShelf\logs`, on macOS to `~/Library/Application Support/PenShelf/logs` (daily files, kept for a week; `--verbose` adds debug messages). Nothing from the log is sent anywhere. **Report a problem** in the About panel (the **?** button in the sidebar, on macOS in the app menu), or the window shown after an unexpected error, lets you copy a problem report (app version, system, the error and the end of the log, with your profile folder hidden) and open a pre-filled [GitHub issue](https://github.com/TomOndrej/PenShelf/issues/new). Crash reports are also saved as `crash-*.txt` in the same folder.

At start the installed app asks GitHub whether there is a newer version. It downloads and installs one only after you click **Update** and confirm. The About panel shows the installed version and can check again at any time.

## Accessibility

PenShelf works with the keyboard alone, with Narrator, in high contrast and zoomed up to 200 % (target: WCAG 2.2 AA / EN 301 549). Keyboard shortcuts, known limitations and the rules for contributors are in [docs/accessibility.md](docs/accessibility.md).

## License

[MIT](LICENSE)
