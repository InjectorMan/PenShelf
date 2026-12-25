# Accessibility

PenShelf aims at **WCAG 2.2 level AA**, read for desktop software through WCAG2ICT, as required by **EN 301 549 v3.2.1, chapter 11 (Software)**. That is the standard behind the European Accessibility Act and the Czech act 99/2019 Sb. The app is usable with the keyboard alone, with a screen reader (Narrator on Windows), in high contrast and at 200 % text size.

This page is for users and contributors: what the app supports, how to keep it that way, and what still has to be checked by hand.

## Keyboard

Every action works without a mouse. Tab moves between the parts of the window, the arrow keys move within a list, and the focus is always visible. When the control that has the focus disappears (for example **Undo** once it is used, a book that leaves the filter, or a page switched with a shortcut), the list of the page takes it over; a page picked in the sidebar leaves it there. A button that is only disabled until its command is done gets it back; when that takes long, Tab or an arrow key goes on from the list. With a mouse the list neither scrolls nor selects anything because of that. After a visit to another app it is where it was.

| Where | Key | Action |
| --- | --- | --- |
| Anywhere | F5 | Reload the catalog and the pen |
| | Ctrl+B | Open the backups |
| | Ctrl+plus, Ctrl+minus, Ctrl+0 | Zoom in, zoom out, back to 100 % (also Ctrl + mouse wheel) |
| | Ctrl+F | Move to the search box |
| | Ctrl+Z | Undo the last change of the pen while Undo is offered; in a text box undo the typing |
| | Ctrl+Shift+U | Update all books that have a newer version |
| | Ctrl+. | Cancel the running transfer |
| | Ctrl+N, Ctrl+O | New sound with the microphone, from a file (Windows and macOS) |
| | Ctrl+E | Eject the pen (Windows and macOS) |
| | Ctrl+1, Ctrl+2, Ctrl+3 | Show the library, the pen, the sounds |
| | Esc | Close the open dialog or panel; the focus returns where it was |
| Confirmation | Enter | The safe answer (Cancel) |
| | Ctrl+Enter | Confirm, for example the deletion |
| Catalog list | Ctrl+U | Upload the selected book to the pen, or update it |
| | Enter | Open the book's page on the web |
| | Delete | Delete the selected book from the pen (asks first, keeps a backup) |
| Pen list | Delete | Delete the selected file (asks first, keeps a backup) |
| | Ctrl+U | Update the selected file to the catalog version |
| My sounds (Windows and macOS) | Enter | Open the sound; on a free sticker record one or choose a file for it |
| | Space | Play or stop the selected sound |
| | Delete | Delete the selected sound (asks first, keeps a backup) |
| Catalog and pen list | Context menu key, Shift+F10 | Open the row's menu |
| Any list | Esc | Hide the tooltip with the full title |
| Backups | Delete | Delete the selected backup |
| | Tab to **Delete all** | Delete all backups (asks first; not while a transfer runs) |
| | Ctrl+R | Restore the selected backup to the pen |
| Catalog picker | Alt+Down, then Up, Down, Enter | Choose the catalog to show; it is kept after a restart and does not depend on the language |
| **?** button in the sidebar (on a Mac in the app menu) | Enter, Space | Open the About panel: version, update check, data folder, problem report |
| Update button (only when there is a newer version) | Enter, Space | Update the app; asks first |
| Language picker | Alt+Down, then Up, Down, Enter | Choose the UI language; the window switches at once and keeps it after a restart |

On a Mac the shortcuts use ⌘ instead of Ctrl, ⌘⌫ works like Delete and ⌘R like F5 (in the backups it restores), and most of them are listed in the menu bar. ⌘W closes the open panel, or the window when there is none, and ⌘M minimizes the window.

Dialogs behave as modal: opening one moves the focus inside, Tab stays inside, and the safe button (Cancel) has the focus, so a stray Enter never deletes anything; a screen reader reads the question together with it. The result of a transfer goes away by itself, but not while its buttons are in use.

## Screen readers

- Every control and every panel has a name, and list rows are read as one sentence: title, details and state (for example "Doprava, č. 1001 · 5 kB, V tužce").
- Filter chips are toggle buttons: the reader announces whether a filter is on, without reading the check mark.
- Status texts (what the list shows, the result of a transfer, a warning about a recording) are read out when they change, without moving the focus. A new status is read when the reader is free; an error interrupts it. The progress is not announced, and nothing is while the microphone records, because it would be in the recording.
- Covers are decorative and hidden from the reader. So are the flags in the pickers: each language is read by its own name ("Čeština", "English", "Polski"), each catalog by its name in the UI language ("Polish books").
- Switching the language rereads nothing from the pen and keeps the search, the selection and the transfer result; the status lines are announced again in the new language.

## Visual

- Text meets 4.5:1 contrast; focus rings, icons and the line that marks the selected item and the shown page meet 3:1, in the light, dark and both high contrast themes. The state of a badge or a filter is never shown by color alone.
- The app follows the high contrast setting of Windows while it runs. On a Mac it does the same with **Increase contrast** (System Settings › Accessibility › Display), which nobody has checked by hand yet.
- The window zooms from 100 % to 200 % and keeps the level you choose. Until then it starts at the Windows text size (Settings › Accessibility › Text size), on a Mac at 100 %. Headings wrap; a long title is shortened with "…" and its full text is in the row name and in a tooltip, which also opens when the row gets the keyboard focus.
- Buttons and filter chips are at least 24×24 px.
- A page header that does not fit on one line (narrow window, large zoom, a language with long texts) moves its buttons below the heading instead of cutting them off (`HeaderPanel`). So does the result of a transfer when there would be room only for a word or two of it next to its buttons.
- In a small window, or a large one at 200 %, a panel takes nearly all of it. The result of a transfer then waits until the panel is closed, and is read out when it can be seen.
- A panel or a question that does not fit into the window can be scrolled with the arrow keys, Page Up, Page Down, Home and End, also when there is nothing in it to stop at with Tab.
- What has failed stays on the screen until you do something about it, so nothing is hidden below it: the page ends above it. In a small window the lists can be scrolled above it, the row with the focus always is, and after ten seconds it takes only one line; a button shows all of it again.

### Known limitations

- Tooltips and context menus are separate popups and are not zoomed.
- Screen reader support targets Windows (UI Automation, Narrator). VoiceOver (macOS) and Orca (Linux) are not tested yet.

## Rules for contributors

- **Names.** Every new control gets `AutomationProperties.Name` from the resx files (`{loc:Tr ...}`), in every UI language. A list row binds its name to an `AccessibleName` property of its view model. `AccessibilityTests` fails for a control without a name.
- **Colors.** Only from `Styles/Palette.axaml`, never hard-coded and never `Opacity` for meaning. Add a new color to all four theme variants; `ContrastTests` checks the pairs.
- **Text.** Use the `h1`, `h2`, `small`, `caption` and `secondary` classes instead of font sizes, and `compact` for a small button. Text that must not be cut silently either wraps or has `TextTrimming` with the full text in a tooltip.
- **Panels.** `MaxWidth` with `HorizontalAlignment="Stretch"`, never a fixed width, and the name on the `UserControl`: a screen reader does not see a `Border`.
- **Status.** A text that reports the result of something gets the `live` class (`error` for failures). `Announcer` reads it out: a reader learns only about changes of what it already knows, so a live region of its own that is hidden until there is something to say would stay silent. `Announcer` goes around everything in the window, so the control with the focus is always inside it. A text that changes many times a second gets neither.
- **Keyboard.** A new action needs a key or a reachable button, a new dialog goes through `OverlayHost`, and a new list attaches `views:ListKeyboard.IsEnabled="True"`.
- **Size.** Buttons are at least 24×24 px (`StatusAndScaleTests`).
- **Tests.** UI changes get UI tests; `KeyboardOnlyTests` walks the main scenario with the keyboard alone.

## Manual check before a release

Automated tests cover names, contrast, sizes and keyboard paths. A person still has to check:

1. **Narrator** (Win+Ctrl+Enter): walk catalog › upload › pen › delete › backups › restore. Each row, button and dialog must be read with a sensible name, and the result of the delete must be read even while the focus stays in the list.
2. **Accessibility Insights for Windows**: FastPass on the main window, the backups and a confirmation; no errors.
3. **High contrast** (Win+Left Alt+Print Screen): switch it on and off while the app runs; everything stays readable.
4. **Text size 200 %** in Windows settings, restart the app: nothing is cut off and every action is reachable, in every UI language.
5. **Keyboard alone**: the same walk as in point 1, without touching the mouse.
