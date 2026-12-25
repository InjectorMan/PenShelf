# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

PenShelf is a desktop app (.NET 11, Avalonia 12, CommunityToolkit.Mvvm) for the Albi talking pen. A sidebar switches between its pages. The library is a book catalog from [albi-katalog](https://github.com/TomOndrej/albi-katalog): Czech, Polish or English, picked by the user independently of the UI language. The pen page shows the content of a connected pen, and on Windows and macOS another one the user's own sounds. The pen is a FAT32 USB disk labelled `ALBI` that holds `*.bnl` book files in its root. The UI is in Czech, English and Polish; on the first start it follows the OS language, else English.

## Commands

```
dotnet build -c Release                       # warnings are errors (Directory.Build.props)
dotnet test -c Release                        # all three test projects
dotnet test tests/PenShelf.Core.Tests -c Release --filter "FullyQualifiedName~BackupTests"
dotnet run --project src/PenShelf.App         # last chosen UI language; first start: the OS language if supported, else English
dotnet run --project src/PenShelf.App -- --lang en   # overrides the saved choice for this run
```

- Stop a running `PenShelf.exe` before building. Otherwise the App DLL is locked and the build fails.
- `PENSHELF_CATALOG_URL` replaces the published catalogs with a single one from that URL (the picker is hidden).
- App data lives in `%LOCALAPPDATA%\PenShelf` (`catalogs/<id>.json` cache, covers, downloaded books, backups, `settings.json`). On macOS and Linux it is the matching per-user folder (`AppPaths`).
- Package versions are managed centrally in `Directory.Packages.props`.

## Tests

| Project | What goes there |
| --- | --- |
| `tests/PenShelf.Core.Tests` | Core logic: matching, transfers, backups, catalog client. Use temp folders as fake pens. |
| `tests/PenShelf.App.UnitTests` | App logic that needs no window, e.g. `FilterChips`. |
| `tests/PenShelf.App.UiTests` | Headless click tests of the real main window (Avalonia.Headless.XUnit, `[AvaloniaFact]`). |

- All test projects use **xunit v3**, which Avalonia.Headless requires. They are `OutputType Exe` and suppress `xUnit1051`.
- UI tests go through `UiSession`. It starts `AppHost` with fakes (`FakeServer` serving `TestCatalog`, `FakePen` folders, `FakeDriveProvider`, optional `TimeProvider`) and clicks, types and waits like a user would.
- `UiSession.Screenshot()` writes PNGs to `bin/<cfg>/net11.0/screenshots/`. Look at them after layout changes. CI uploads them when a test fails.
- Folders that stand for pens are unplugged with `Cable` (`tests/Shared`): Windows does not rename a folder with an open file in it.
- Text is higher in Windows (Segoe UI) than in the fonts of most Linux systems. Do not test exact sizes of texts; after layout changes run the UI tests also with a high font, e.g. Noto Sans as the default one.
- UI tests run serially (`DisableTestParallelization`), because `Loc` culture is process-global; in the unit tests only `LocTests` runs alone.
- `RandomFaultsTests` (one transfer and its "Undo"), `RandomPensTests` (two pens, many transfers, "Try again") and `RandomClicksTests` (the user's recordings) try random accidents and check that nothing disappears without a word. A few of them run every time; after a change of the queue, of the failed jobs or of the recordings run thousands, see their remarks.
- Every UI change gets UI tests for the XAML wiring and main scenarios. Pure logic gets unit tests for the edge cases.
- Accessibility (WCAG 2.2 AA) is guarded by `AccessibilityTests`, `KeyboardTests`, `KeyboardOnlyTests` (the main scenario without a mouse), `ContrastTests` and `StatusAndScaleTests`. The rules for new controls and the manual release check are in `docs/accessibility.md`; keep its shortcut table up to date.

## Architecture

**`src/PenShelf.Core`** has no UI dependency. **`src/PenShelf.App`** holds the Avalonia views and view models with compiled bindings (`x:DataType`). View models use partial `[ObservableProperty]` properties.

**Composition** happens in `AppHost.Create(AppHostOptions, …)`. Production and tests share this path; tests swap the HTTP handler, paths, drives, clock and URL launcher. `CatalogViewModel` needs an upload target and `PenViewModel` needs the catalog. `UploadTargetProxy` breaks that cycle.

**Pen detection:**
- `PenWatcher` polls `IDriveProvider` and `PenDetector` recognizes pens.
- `PenDrive.Connection` is a number `PenWatcher` gives to every connection. Compare that (`IsSameAs`), never the root: another pen (they are all the same) or another disk may be in the same place a moment later. `PenWatcher.Find` gives the pens that may be one that was unplugged; those that were connected at the same time are not among them. `PenMemory` knows a pen by its books: they are the same as when it was connected the last time, apart from what a transfer was just changing when it was unplugged. When it cannot tell, the user is asked, about each pen by its name; the pens may be exchanged before the answer.
- `PenDrive.Key` tells whether anything has changed; it deliberately leaves out free space.
- `PenContentReader` lists the root `*.bnl` files and the user's sounds; it reads metadata and the headers of the recordings, never whole files.

**Catalogs.** `CatalogSource.Published` lists them; the first (Czech) is the default. `CatalogViewModel` keeps all of them loaded and shows one, `CatalogPickerViewModel` switches it and saves its id in `settings.json`. A late answer of a catalog no longer shown must not replace the list. `Book.Id` is unique only within one catalog; use `Book.Key` to identify a book.
Adding a catalog: one entry in `CatalogSource.Published`, its name (`Catalog<Id>` in every resx) and flag in `CatalogOption`.

**Matching** (`PenCatalogMatcher`) pairs pen files with catalog books in two ways:
- **By content.** Only for files whose size equals a catalog file. It reads the first 64 KiB of the file and compares it to `prefixSha256` in the catalog (old catalogs: 1 MiB `headSha256`). The result is `Current`.
- **By name.** Everything else is matched through the number in the name or the normalized name (`FileNameKey`, exact keys, no fuzzy matching). The result is `Older` or `Unknown`.
- `Older` with several candidate books is ambiguous, unless all candidates have identical files (`IsSingleContent`, e.g. a book and its bundle with the pen).
- Pen files are matched against **all** loaded catalogs, the shown one first, so a Czech pen stays recognized next to the Polish catalog. By content the shown catalog wins; by name the strongest match wins (the very file name, number and name, name, number, lost letters), and a tie goes to the edition of the pen (the one most files certainly come from), then to the shown catalog. The editions reuse numbers and names for other books (`betlem_2597.bnl` and `2597_betlejem.bnl`), so a number or a name alone counts only within the edition of the pen, only when no other edition has it for another book, and only when all catalogs are loaded. What is not certain is `IsDoubtful`: shown as "maybe", never replaced. Before changing these rules try them on the names in all published catalogs, also on pens with files of two editions.
- Reads are strictly sequential, because the pen hardware (ZC3306 controller) copes badly with parallel I/O and is slow (~5 MB/s). `PrefixCache` keeps the hashes of unchanged files and remembers the damaged ones until the user has the pen read again, because the pen is matched again after every transfer while the next one already writes.
- A file that gives a read error is `Unknown` with `IsUnreadable`; only a missing pen folder means that the pen is gone.
- `PenViewModel` keeps the matched sets per `_matchedPen`. Until the shown pen is matched (also after switching the catalog), `Check()` answers `Checking`, which stops the catalog badges from flickering.

**Transfers.** `TransferQueue` runs every pen operation in one worker, in order, so pen writes never overlap. While the running job works with the pen, the next upload that waits is already being downloaded (`DownloadAhead`): one book at a time, never next to another download. That job stays `Queued` with `IsAhead` set and is announced by `AheadChanged`, not by `JobChanged`; a failure is not told, the job tries again in its turn. The job kinds:

| Kind | Steps |
| --- | --- |
| `Upload` | Fails at once when the pen has no room for the book. Download through `BookStore` (SHA-256 verified, cached by hash), all of it before the pen is touched. Then `PenWriter` writes `<name>.part`, verifies the first and last 64 KiB and renames it. It never overwrites; a different file with the same name raises `NameConflict`. |
| `Upload` with `Replaces` (an update) | The new version is written and verified next to the old one. Only then are the old files backed up and removed (`makeWay`) and the new one gets its name, so a failure or a cancellation leaves the pen as it was. Without room for both, the old files go first; whatever was removed comes back when the job fails (`PuttingBack`). When even that is not possible, the job is `HasLostOld` and the user is told that the file is only among the backups; the next attempt goes on from there (`GoOnWithLost`), so it puts the file back when it fails as well. |
| `Delete` | `BackupStore.CreateAsync` (copy plus a SHA-256 check) before `PenWriter.DeleteAsync`. |
| `Restore` | Writes a backup back to the pen. What it replaces gets a backup of its own first: another version of the book, or what is on that sticker now. A song whose short name belongs to another song meanwhile gets a new name. **Undo** (`EnqueueUndo`) is one such job for all the files that a deletion or an update has removed, and what the update has written makes way for them: either all of it happens, or the pen stays as it was. |
| `Sound` | Writes a prepared sound to its place, in the same way as an update when there is one already. |
| `Name` | Writes a name into a recording on the pen, with a verified copy made before and dropped after. |

- Every job begins with `RemoveLeftovers`: what interrupted writes left (`*.part`) and the `._*` files macOS puts next to a file, also when somebody copies it in Finder.
- `PenFileRef.Size` is what the user saw. A file of another size under that name is somebody else's (`FileChanged`) and is not deleted, replaced or named, unless the user has read that and tries it again (`takesChanged`); that is about the file that was found there then, not about yet another one.
- The next attempt takes over what the last one has left behind (`TransferJob.After`): what it has removed and what it has written.
- A job canceled before its turn leaves the queue at once, so it is never in the way of the same thing ordered again. When a pen is gone, `EndWithoutPen` fails all its jobs. The system may say first that it cannot read or write, and only a moment later that there is no disk; such an error is told as `PenGone`, too (`LeavingTime`).
- A job that ended is in `TransferQueue.Ended` until the UI takes it over (`TakeEnded`), so that nothing is lost between two looks, e.g. when the window is just being closed.
- macOS counts the room of a deleted file a moment later. `PenWriter.FreeSpaceAsync` waits for it; do not decide by `FreeSpace` right after something was deleted.
- `BackupStore` keeps verified copies under `<data>/backups` with an atomic `index.json`. Copies older than 30 days are pruned. A damaged index never deletes recent files.
- `TransferJob.Backups` and `CanUndo` drive the Undo button in `TransferBarViewModel`.
- What failed (and a sound whose transfer was canceled) waits in `FailedJobs` and stays on screen next to the results of the others, until the user tries all of it again (`EnqueueAgain`, in the original order and only on its own pen) or lets it go. A new failure of the same thing takes its place and takes over what it has lost (`HasLostOld`); only the finished thing on that pen, or the file found there when the pen is read (`LookForLostAsync`), makes an end of it. Only then the local file of a sound may be deleted: it may be a recording that exists nowhere else. Without the pen a job fails before it downloads anything.

**Sounds of the user** (`PenShelf.Core/Sounds`, page `SoundsPanel`, Windows and macOS: `AppHostOptions.Sounds` is null elsewhere and the page is hidden). A sticker REC306 plays `Rec/Rec306.wav`; MP3 files in the root are played with the power button.
- `PenSounds.IsSafePath` is the only door for these paths; `PenWriter`, `BackupStore` and the queue (`TransferKind.Sound`) accept nothing else besides books.
- The pen records IMA ADPCM with 64-byte blocks, which macOS cannot open: `WavFile.DecodeAdpcm` does it. New sounds go through `ISoundTools` (macOS: afconvert, for MP3 ffmpeg; Windows: Media Foundation called directly in `MediaFoundation.cs`, played with winmm) and `SoundLevel`, always as 44.1 kHz 16-bit stereo.
- `ISoundRecorder` records with the microphone (`MacSoundRecorder`: Audio Queue Services, `WindowsSoundRecorder`: waveIn, both over P/Invoke, nothing to install). It is on only between the two clicks in `SoundRecorderViewModel`; the app bundle needs `NSMicrophoneUsageDescription`. Only recordings get their silence cut off.
- A recording exists nowhere else, so nothing may throw it away without a question: its panel (`IRecordingPanel`) stays open when the pen is unplugged and asks before it closes, and the file belongs to it until `EnqueueSound` has taken it over. Another panel must not replace an open one (`OverlayHost.IsOpen`). While somebody records again, the last good take waits (`IRecordingPanel.Behind`) until the new one is sent, and "Cancel" leads back to it; those before it are dropped once the new one has been ended by the user and prepared. Another sound for the same place never drops one that waits in `FailedJobs`.
- A sticker stays busy until the pen has been read again after a transfer (`PenViewModel.BusyFiles`), otherwise the next sound would be offered the same place.
- Playing reads the pen, so it is only possible while nothing else does and stops when a transfer starts or the pen is ejected.
- The name of a recording is inside its file (`WavFile.SetTitle`: a LIST/INFO chunk behind the sound), so it travels with the pen and ends when the pen records over it. Naming (`TransferKind.Name`) changes the file in place; the verified copy made before is dropped once it succeeds. Names of MP3 songs stay on this computer (`SoundNotes`), because some pens stumble over ID3 tags.

- The MP3 encoder of Windows adds an ID3 tag and loses what it still holds at the end: `Mp3File.RemoveTags` and the silence in `Mp3Writer.Finish` are there for that.
- `WindowsSoundTests` run the real functions of Windows and are skipped elsewhere, so a change of them has to go through the CI.

**Pen file names are validated FAT32 names** (`PenWriter.IsSafePenFileName`), independent of the host OS. On Linux and macOS `\` is a legal character, and that once let `..\x.bnl` through on CI.

**UI patterns:**
- Dialogs are overlays inside `MainWindow` (`OverlayHost`: a panel such as `BackupsViewModel`, with an optional `ConfirmDialogViewModel` on top). The results of transfers (`TransferBar`) lie over a panel and under a question. Once a panel is open, its top edge stays where it is; when the results would cover it, it gets shorter (`RoomForResults`), and in a window too small for both the results wait until it is closed (`MainWindow.PlaceOverlays`). A success floats over the page for a few seconds; a failure stays, so the page ends above it. There are no extra OS windows, so they behave the same on every OS and in headless tests.
  The one exception is `ProblemReportWindow` after a crash (`CrashHandler`), because the main window may be what is broken; it hosts the same `ProblemReportView` that **Report a problem** in the About panel (`AboutView`, the **?** button) shows as a panel.
- A click must not do something else than what the user sees, because something has just moved. New rows wait while the mouse is over the list (`BackupsViewModel.IsListInUse`), a result that has just appeared lets clicks through (`TransferBar.ClicksPass`), the cards keep their place when the notice above them goes away, the second click of a double click is only for the thing the first one was for (`MainWindow.OnAnyPress`), a press on a button does not scroll its row, and the end of a list stays while the mouse is over the page. `SteadyWindowTests` check that.
- Colors live in `Styles/Palette.axaml` per theme variant (light, dark and the high contrast variants from `Theming/ContrastTheme`); `Styles/Badges.axaml` applies them to badges, filter chips and the `secondary`/`error` text classes. Use these instead of hard-coded colors or `Opacity`: `ContrastTests` checks every pair against WCAG contrast. Text sizes use the `h1`/`h2`/`small`/`caption` classes; a status text the narrator should read out when it changes gets the `live` class (`error` makes it interrupt), and `Announcer` does it.
- `MainWindowViewModel.Zoom` scales the whole window (Ctrl+plus/minus/0, Ctrl+wheel, up to 200 %). The level the user picks is saved in `settings.json`; without one the window starts at the Windows text size (`SystemTextScale`), which Avalonia does not apply itself. Controls stay at least 24×24 px and text is not cut off without an ellipsis at 200 % (`StatusAndScaleTests`). `FilterChips.Apply` combines search with label filtering. Labels are suspended while no row has one, so a disconnect never leaves an empty list.

**Releases** (`docs/releasing.md`). A tag `vX.Y.Z` is the only source of the version; `release.yml` packages the app with Velopack into a draft GitHub release. The package id is `TomOndrej.PenShelf` and must never change or become `PenShelf`: the installer replaces and removes its whole `%LOCALAPPDATA%\<id>` folder, and `%LOCALAPPDATA%\PenShelf` holds the user's backups. `VelopackApp.Build().Run()` stays the first line of `Main`.

**One running app.** On Windows a second start only shows the window of the first (`SingleInstance`). `BackupStore` still reads its index again before each change, because an older version may run next to it.

**Closing.** `MainWindow.OnClosing` lets the window go only when nothing would be lost (`LeavingViewModel`): otherwise it asks, stops the transfers while the window is still there (`TransferQueue` takes no orders from then on), and then closes it. Putting a big book back takes minutes; the app waits as long as the pen answers and gives it up only after 30 s of silence. When something is missing on the pen in the end, the window stays to say it (`TransferQueue.Resume`). Only a system that is shutting down gets no question.

**Focus.** `MainWindow.OnFocusGone` is the one place that notices that nothing has the focus, whatever the reason; `ListKeyboard` returns it to the row at the same place. After a panel or a question it goes back to the same item (`FocusTarget`): a list that was read again uses its rows for other items, so never remember a row. Do not focus anything while the window is not active: Avalonia gives the focus back by itself then. Somebody with a mouse must not notice any of it: a row that was clicked passes the focus on without selecting or scrolling.

**App updates.** `UpdateViewModel` offers a newer published release (`IAppUpdater`, in production `VelopackAppUpdater`; off when the app runs from source) and installs it only after the user agrees. It checks at start (a failure stays silent) and on demand from the About panel, which tells how the check ended. Installing restarts the app, so it must never start while `TransferQueue.Pending` has a job, a new recording is not on the pen yet or another PenShelf runs. `PENSHELF_UPDATE_URL` replaces GitHub with another address or a folder with packages.

**Diagnostics.** Core classes take an optional `ILogger` (default `NullLogger`), and `AppHost` passes them `AppHostOptions.LoggerFactory`. `AppLog` writes daily files to `AppPaths.LogsDirectory`. `CrashHandler` logs unhandled errors and saves `crash-*.txt`. `AvaloniaLogSink` adds Avalonia's own warnings and errors (e.g. broken bindings) to the same log. Nothing is sent anywhere: `ProblemReport` builds the text the user copies, with the profile folder redacted, and a pre-filled GitHub issue link. Log messages must not contain personal data; that includes the names the user gave their sounds (`TransferQueue.NameForLog`). Errors of the system contain paths, so `PrivateNames` hides sound files and names of disks in everything that is written or reported. Put paths in log messages in quotation marks (`'{File}'`): that is how it knows where a name ends. A build given out by somebody else sets its own page for reports with `-p:IssuesUrl=...` (`AppLinks.Issues`); the About panel then says that it is a modified version.

**Localization.** All texts live in `Resources/Strings.resx` (Czech, the neutral language) and `Strings.<code>.resx`, and are read through `Loc.Get/Format` in C# and `{loc:Tr Key}` in XAML. Every new key goes into every file; `LocTests` checks that each language has all keys with the same `{n}` placeholders.
- The language switches while the app runs (picker at the bottom of the sidebar, on macOS in the menu bar; `LanguageViewModel`) and is saved in `settings.json` (`UserSettingsStore`); `--lang` overrides it for one run. Without a saved choice the app starts in the OS UI language when it has it (any region), otherwise in English. Tests start in Czech (`Loc.Default`, the neutral resources).
- `{loc:Tr}` is a binding that follows `Loc.LanguageChanged`. Texts a view model composes must be rebuildable: `AppHost` calls `MainWindowViewModel.RefreshTexts()`, which passes it on to the panels and their rows. Keep the inputs (a key, a match, a job), not only the finished string.
- Format with `Loc.Culture`, never `CultureInfo.CurrentCulture`: the thread culture flows with async calls, so code resuming after an `await` would still format in the old language.
- Adding a language: `Strings.<code>.resx`, a flag rendered by `tools/render-flags.py` into `Assets/Flags`, the code in `SatelliteResourceLanguages` (PenShelf.App.csproj) and one entry in `Loc.Languages`.

## Conventions

- Code, comments, logs, exception messages and commit messages are in English (UI texts go through the resx files). Commits follow Conventional Commits (`feat:`, `fix:`, `test:`, `refactor:`, `docs:`).
- The repository is public. Keep personal data and machine-specific paths out of code, tests and fixtures.
- `main` accepts changes only through pull requests, and "Build and test" must pass on Windows and Ubuntu. macOS runs too but is not required.
- The pen is a fragile, slow device: never overwrite or delete a pen file without a verified copy, and keep pen I/O sequential through `TransferQueue`.
