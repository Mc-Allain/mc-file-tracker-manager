# MC File Tracker Manager

A Windows desktop app for backing up files from your PC to an external drive. It compares a PC folder with a backup folder and shows only what needs backing up: **new**, **new folders** and **modified** files. It can also restore just the files you need. It's a simple, SVN-like tracker, not full version control.

## Safety rules

- **Nothing in a backup is deleted or overwritten by the app on its own.**
  - When a file changed, its old version is moved to `_versions\` in the target, named with the old file's date.
  - The one exception is old versions of large videos (see below). Even those are deleted only when you choose it, and you confirm again.
- **Copies are safe.** Each file is copied to a temporary name (`*.mcft-tmp`), flushed to disk, checked (and by default read back and compared), and only then given its real name. If you unplug the drive or cancel, nothing is left half-copied.
- **Files only in the backup** (deleted from the PC) are shown and never cleaned up by the app. You can delete files yourself through the delete queue, always after confirming.
- **Restores only read the backup.** Existing files on the PC are never overwritten: you choose Skip, Keep both, or Ask.
- **Free space is checked** before every copy.
- **Table columns:** in every table, drag the edge of a column's header to resize it, or **double-click** that edge to fit the column to its widest value (capped at 500 px). Result tables (Compare, Find copies, Check duplicates, Delete queue) measure every row, not only the ones on screen. The Settings rules and groups tables, the group editor, the folder pair dialog's rules and the Ignored folders and files dialogs fit the space they have (the wide text columns share what's left), and scroll sideways if you make them wider. Widths are remembered in the app's settings; right-click a header › **Reset column widths**.
- **Download path question:** opening a target without a download path asks for one. **Don't show again for this target** stops that question for that target only (set it any time with Change… on the Download path bar). Comparing the download path, Restore and Create folders still ask, since they need it.
- **Folders can't be nested.** The download path can't be inside the target, or the other way round.
- **A folder pair's PC folder (and Find copies' Path A) may contain the target**, e.g. `D:\` with the target at `D:\Backup`. The target's folder (only that exact folder) is then skipped whenever that PC folder is read: comparing, backing up and Find copies, with a line above the results saying so. The folder pair dialog shows a note instead of an error. Still refused: a PC folder inside the target, or the target itself. Backing up never copies anything from inside the target, and the delete queue refuses a PC folder that contains it.
- **Same-drive warning:** you're warned when the PC folder and the backup are on the same drive.
- **Drives are recognised by their volume serial number,** not the drive letter.
- **Symlinks, junctions and OneDrive online-only files are skipped,** so a scan never loops or downloads.
- **Logs:** every run is logged in `_MCFileTracker\logs\` on the target and in the app's history.

## Your settings can't get lost

- **Settings travel with the drive.** Each target's settings (download path, folder pairs, pair groups, ignored folders and files, video limit) and its history are copied onto the target itself, in `_MCFileTracker\target.json` and `_MCFileTracker\history.json`. They're updated a moment after every change, when the target connects, and when the app starts. Log file paths and the delete queue stay on the PC.
- **Restore from the drive.** When a connected drive has saved settings that the app on this PC doesn't know (new PC, lost app data), the targets screen shows **"Saved settings found for … — Restore settings / Not now"**. **+ Add drive** and **+ Add folder** on such a drive ask **Restore the saved settings and history** (default) or **Start with empty settings**. Nothing is restored without your click.
- **Earlier versions.** The last 10 versions of the targets list are kept in `backups\` in the app data folder (one per run, then at most every 10 minutes). **Settings › Restore an earlier version…** lists them with what's in each, and asks before putting one back; the current one is kept as a version too.
- **One copy at a time.** Starting the app while it's open brings the open window to the front instead of starting a second copy, so two copies can never save their own (older) settings over each other.
- **Not inside another app.** If the app is started from inside another app's container (for example a terminal inside the Claude app), Windows would give it that app's private copy of AppData, where your settings aren't. The app then doesn't start, and says to start it from your own terminal or `MCFileTracker.exe`.

## How it's organised

- **Targets (home screen):** your backup destinations, either a whole drive or a folder on one. Each card shows the format (NTFS/exFAT), free space, connection state and last backup.
- **Export / import:** on the targets screen. Pick which targets go into a `.json` file. It holds their settings: drive, download path, folder pairs, pair groups, ignored folders and files, and video limit; never files from the drives. **History** and **full log files** are optional per target (unticked; History/Logs All · None in the footer). Log files can only be included with history; over 50 MB of logs asks first, and logs no longer on this PC are skipped and counted. On import you pick which targets to add. For one that's already in the app you choose Skip (the default) or Replace its settings; its history is kept. History in the file can be imported per target (unticked) for an added or replaced target, never on Skip: it's merged with the history already there (the same run once, newest first, at most 500). Imported log files go to this PC's logs folder (a new name if one is already there), so Open log file works. PC folders that don't exist on this PC are kept and marked so you can pick them again. Import never touches any drive.
- **Inside a target:**
  - **Download path:** this target's own PC folder. Restored files land here. You also stage files here to back them up, by copying them in yourself or dropping them on the window.
  - **Compare & back up:** compare the download path with the target root, or a folder pair, or a pair group. Empty folders are ignored. New folders show as one collapsible row. Unchanged files and files only in the backup are hidden until you turn them on.
    - **Only New and Modified are shown after each comparison;** Unchanged and Only in backup are off until you turn them on (their counts still show on the chips and in the totals).
    - **Ignored folders and files… (n)** (one line above the results): one-off rules for this comparison, both sides, until the app closes, kept per source (the download path, each folder pair). Type a folder or file rule (with Within), or **+ Add from Settings** (rules and groups, by reference: they keep their Within). Greyed out: what's already used (Compare (Download path) ticks for the download path, the pair's own Compare ticks for a folder pair) or already added. Adding filters the current comparison at once; removing compares again by itself (ticks and filters kept). Backing up follows the comparison.
    - **Nothing is ticked by default:** tick what to back up, or use **Tick all shown** (it ticks only the rows the filters show).
    - **Opening or closing a folder** in the results inserts or removes just its rows, so the list keeps its scroll position; changing a filter, the search or the sort keeps the selected row in view.
    - **Pair groups:** the results come in one collapsible section per folder pair (the header shows its counts); sections you collapse stay collapsed while you filter. Each section header has a tickbox: it ticks the files of that pair that the filters show (like Tick all shown), and clicked again unticks all of that pair's files; it shows ticked, partly ticked (–) or empty, and is greyed out when the pair has nothing to back up in view. **Folder pairs: All · Photos 124 · Docs 18** chips show only the pairs you pick; the status counts, totals, Tick all shown and CSV follow them, and **Back up takes only the ticked files in the pairs shown** (the button says e.g. "Back up 40 files (2 of 6 pairs)…", the preview lists each pair, and files ticked in hidden pairs are counted but not backed up).
  - **Find copies:** checks every file in Path A (a PC folder) against Path B (a folder in the target, or the whole target) and all its subfolders. It shows which files are **not found** anywhere, which are **similar** (same name, different size), which were **found elsewhere** (in another folder), and which are in the **same place**. With the content option, renamed copies are found too. It only reads; `_versions` doesn't count as a copy. **Search with** picks Custom (your own Path A / Path B), a folder pair (its PC folder against its folder in the target and all its subfolders), or a pair group (each folder pair in its own collapsible section, with its counts in the header). The Folder pairs tab also has a **Find copies** button for the selected folder pair or pair group. **Ignored folders and files… (n)**: one button on the tab, with a one-line summary of what's ignored (hover it for the full list). It opens a dialog with a table of every rule (folder pair for pair groups, side A/B, folder or file, rule, ✕) and a form to add one: the folder pair (pair groups only), A or B, Folder or File, then a typed name/path or Browse…. Each folder pair (and Custom) has its own lists; they aren't saved and are cleared when the app closes. Find copies uses the built-in ignores but not the folders you added in the target's Settings.
    - **Back up the Not found files:** only Not found rows can be ticked (nothing is ticked at first); **Tick all shown**, **Untick all** and **Back up ticked…** are under the results. The dialog backs them up under **Path B** (each folder pair's own Path B; **Change…** picks a folder inside it), either **keeping their folders from Path A** (default) or **directly in the folder**. Without folders, names used more than once among the ticked files are warned about and the later ones become `name (2).ext`; the preview lists every destination. Copies use the same safe backup as Compare (checked; nothing overwritten). Afterwards the rows show **Backed up ✓** and where they went; it's in History. Until the next search, right-click › Open found copy (in Explorer or read-only) and "Add backup copy to delete queue" on those rows use the file just backed up.
    - **+ Add from Settings** in the Ignored folders and files… dialog: rules and groups from Settings for this session, on Path A (default), B or both. Greyed out: what the folder pair already uses for Find copies (for Custom: what's ticked Find copies (Custom) in Settings), or what's already added.
    - Typed rules in that dialog go on side **A** (default), B or Both; one on both shows as **A + B** and ✕ removes it from both. Closing the dialog updates the results by itself: rules added to Path A take the rows out at once; Path B changes or removals search again (Not found ticks kept).
    - **Type filter** (All types, Images, Videos, …) next to the search box.
    - **Pair groups:** the same folder pair chips filter the sections, counts, totals and CSV; collapsed sections stay collapsed when filtering. The tickbox on a section header ticks that pair's shown Not found files (clicked again: unticks all of its files).
  - **Check duplicates** (tab after Find copies, Ctrl+8): lists files that are in more than one place, **inside the target** (the whole target or a folder in it; `_versions` and `_MCFileTracker` are skipped) or in a **custom path** (any folder; a folder that contains the target skips it). **Same name and size** (quick, the default) or **same content** (files of the same size are read: the first 64 KB, then the whole file). Empty files aren't listed. Ignored: the built-in rules plus the rules and groups ticked **Check duplicates** in Settings › Ignored folders and files. One collapsible section per set (copies, size, space that could be freed), largest first; filters by type and size, and search. Checking only reads. To clean up: **Tick all but one** (keep the shortest path, the newest, the oldest, or the one in a folder you pick), then **Add ticked to delete queue** (backup side for files in the target, PC side otherwise). Every copy of a set is never queued, counting copies already in the queue. Right-click: open (a read-only copy for files in the target), open in Explorer, copy path, **add to ignored folders / files** (the same dialogs as Compare: common folders with ↑ / ↺, this path only or this name everywhere; temporary, or saved in Settings with only **Check duplicates** ticked, files as individual rules up to 5, else a group), add to delete queue. **Ignored folders and files… (n)** on the tab is Compare's dialog for this tab's session list (one for inside the target, one for a custom path; cleared when the app closes): adding takes copies out at once (a set left with one copy goes), removing checks again by itself. A path rule counts from the folder that was checked.
  - **Search whole backup** (Compare tab): looks for the New files anywhere in the target. Ones already backed up in another folder are unticked and tagged "in backup elsewhere".
  - **Folder pairs** tab, with two sub-tabs:
    - **Folder pairs:** a PC folder ↔ a folder in the target.
    - **Pair groups:** named sets of folder pairs compared and backed up together.
  - **Right-click › Add to ignored folders…** (Compare results): the selected rows' folders are brought down to **common folders**: a folder takes the place of its subfolders only when everything in it (on disk, apart from what's already ignored) was selected, so nothing you didn't select is included. They're listed with a tick each (no dropdowns; Tick all / Untick all). **↑** takes a folder up one level anyway, up to the top folder inside the compared folder; it's marked "⚠ also includes things you didn't select" (the tooltip says what) and folders inside it fold into it; **↺** goes back to the suggestion. In Find copies the limit follows the side: A climbs Path A's folders, B the copy's folders in Path B, and Both the folder a row's A and B folders share; where they differ, you choose to follow A's or B's folders (a folder missing on one side is marked "not in Path A/B"). Then you choose how they match (in Compare and in Find copies' Ignore this folder in A / found copy's folder in B): **this path only** (default, saved as e.g. `\Old` or `Projects\old`) or **this name everywhere**. **Where it goes:** **Ignore in this result only (temporary, default)** puts it in this source's session list (Ignored folders and files… above the results, cleared when the app closes); **Save in Settings (permanent)** adds it to Settings › Ignored folders and files and uses it here: the Compare (Download path) tick for the download path, a link (Compare) to the folder pair for a pair. A rule already in Settings isn't added twice; only the tick or link it needs is turned on. Right-click › **Add file to ignored files…** works the same. The rows disappear at once, without comparing again. In the Ignored folders list, a leading `\` means only that folder right inside the compared folder.
  - **Ignored files** (Settings › Ignored folders and files): a name (`notes.txt`, `*.tmp`) skips every file with that name; a path (`Projects\notes.txt`, or `\notes.txt` right inside the compared folder) skips that one file, counted from the compared folder. A full path (`C:\…`) typed or picked with **Browse file…** is turned into that, counted from the deepest of the download path, a folder pair's PC or target folder, or the target; a file outside all of them can only be ignored by name. Saved per target and included in export/import. All rules are shown in one table (Type, Rule, Matches): yours first, each with ✎ and ✕ on its row (✕ asks before removing), then the built-in ones in grey with 🔒. **Edit** with ✎ or a double-click on the rule: it becomes a text box in the row; Enter or ✓ saves (same checks as Add, a full file path is turned into the path from its compared folder), Esc or ↶ cancels. A saved edit clears the comparison (compare again) since it may bring files back.
  - **Within** (optional, per rule, also in ignore groups): the folders a rule counts within, separated by `;`, e.g. `Documents; Videos` (leading/trailing `\` don't matter; `Documents\Projects` and `*`/`?` work). The rule then only applies inside a folder of that name, and counts from it: a name anywhere inside it, `\Release Day` right inside it, `OBS\App BK` that path from it. A Within folder can be the compared folder itself or a folder inside it, never one above it; a Within of several folders (`Medal\Screenshots`) may start above the compared folder as long as it ends at it or inside it, so comparing `C:\Medal\Screenshots` matches but `C:\Other\Screenshots` doesn't: comparing the Documents pair, `node_modules` within `Documents` applies throughout; comparing Pictures, never; comparing the download path, only under its Documents folder. Checked on both sides. Shown in a **Within** column ("(anywhere)" when empty) and in Matches; editable with ✎. `*` as a Within means anywhere. An ignore group can have its own **Within (for the whole group)**: its rules without a Within of their own use it (shown grey as "Documents (group)"); a rule's own Within overrides it, and `*` makes one rule apply anywhere. Every Within box has a hint, a tooltip with examples, and points out a bad value (e.g. a full path) as you type.
  - **Where each rule is used (when no folder pair is involved):** every rule in the table has two ticks, **Compare (Download path)** (comparing the download path, the Restore tree, Search whole backup) and **Find copies (Custom)** (Find copies with Path A / Path B typed in). New rules start with Compare only; untick both to keep a rule without using it. Built-in rules are always on. These ticks never reach folder pairs.
  - **Find side (Custom)** (a dropdown in the table, for rules and for groups): **—**, **A** (the PC folder, Path A), **B** (the target, Path B) or **A + B**: which side Find copies (Custom) leaves it out of. It follows the Find copies (Custom) tick: "—" when unticked; picking a side ticks it, "—" unticks it, and ticking it starts on A. Compare always uses both sides. Adding or ✎ editing a rule doesn't ask for a side.
  - **Folder pairs have their own Find side** per rule and group (Folder pairs › Edit, next to the pair's Find copies tick, working the same way). A pair's side never changes Settings' Find copies (Custom) tick or side, and the other way round.
  - **Ignore groups** (Settings, under the rules): named sets of folder and file rules, with the same two ticks (new groups: Compare only). ✎ edits a group's name and rules, ✕ deletes it (asking first, and listing the folder pairs that use it). Every target gets a starter group **Dev junk** (`node_modules`, `.git`, `bin`, `obj`, `*.tmp`), off until you tick it.
  - **Folder pairs choose their own ignore rules** (Folder pairs › Edit › Ignore rules for this pair): a table of every rule and group of the target, each with this pair's own **Compare** and **Find copies** ticks, separate from the ticks in Settings. A new pair uses nothing until you tick it. In a pair group each pair uses its own. Editing a rule in Settings keeps it linked; removing a rule or group unlinks it (asking first, listing the pairs). The Folder pairs list (`· ignores: Dev junk + 3 rules`), the pair sections in Compare and Find copies, and the Find copies summary ("Uses: Photos: Dev junk") show what applies. Saved with the target, in export/import and the settings copy on the drive.
  - **Right-click › Add file to ignored files…** (Compare results, file rows): **this file only** (default) or **this name everywhere**. The rows disappear at once, without comparing again.
  - **Find copies › ignored files**: the same file rules for one search, per folder pair, added in the Ignored folders and files… dialog (Folder/File). Right-click **Ignore this file in A… / Ignore found copy in B…** adds to them.
  - **Right-click › Ignore this folder in A… / Ignore found copy's folder in B…** (Find copies results): adds the folder to that folder pair's lists for this session (A or B). **Where it goes:** temporary (this session, default) or **Save in Settings (permanent)**: for Custom, its Find copies (Custom) tick and side; for a folder pair, the pair's own link (Find copies) and side, leaving Settings' Find copies (Custom) off. Its Compare (Download path) tick is off; a rule already used there on another side widens to cover both. **Side:** A only, B only or Both (A + B), starting on the item's side. Rows from an A rule disappear at once; for B the search runs again by itself (Not found ticks kept).
  - **Many selected rows:** the folder dialogs use the same common folders; the file dialogs (Add file to ignored files…, Ignore this file in A… / found copy in B…) show a fast list (only the visible rows are drawn) with a count and Tick all / Untick all. **Files saved in Settings (permanent):** with **5 or fewer** ticked, **Individual rules** (Settings › Ignored folders and files › Files) is offered and chosen by default; with more than 5 they **go into an ignore group**: a **new group** (name filled in, e.g. `Find copies – 12 Dec 2026`) or **an existing group** (the dialog says where it's already used, since adding changes it there too). The group is ticked or linked where you right-clicked, like a single rule would be. Folders saved in Settings stay individual rules. Thousands of exact (no * or ?) rules are looked up, not matched one by one, so they don't slow searches down.
  - **Restore:** tick files or folders in the backup. Only those are copied, each with just the folders leading to it.
  - **Go to a folder** (Restore tab): type a path inside the target (e.g. `Projects\Client\2024`, `/` works too, or a full path on this target) and press Enter or **Go**. The tree opens down to it and selects it, without ticking it. Clicking a folder or file in the tree shows its path in the box.
  - **Create folders only** (Restore tab): builds just the folder path from the target root down to each ticked folder (for a ticked file, down to its folder) in the download path. No files are copied, folders inside the ticked one aren't created, and existing folders are left as they are.
  - **Delete queue:** right-click results in Compare or Find copies › the red "Add PC file to delete queue" or "Add backup copy to delete queue". Queued items can be removed again. **Delete…** asks for confirmation and lists every item. Items that are the only known copy, or that would be deleted permanently (drives without a Recycle Bin), are marked in red, and you must tick "I understand" first. Each item is checked again before deleting: anything changed since it was queued is skipped. Deleted items go to the Recycle Bin where the drive has one. Empty folders left behind are kept, and every delete is logged in History.
  - **History:** every compare, backup, restore and copy-in, with its log.
  - **Settings:** this target's ignored folders and large-video limit.

### Large videos

Video types: `.mp4 .mkv .mov .avi .wmv .m4v .webm .ts .flv`. The limit is set per target (200 MB by default), and changing it asks you to confirm.

When a video changed and its old version in the backup is bigger than the limit:

1. The new version is copied and checked first. The old one stays untouched.
2. A review lists these videos. For each you choose **Keep old** (moved to `_versions\`, the default) or **Delete old**.
3. Deleting asks for one more confirmation.
4. If you cancel the review, the backup stays exactly as it was.

### Ignored folders

Built-in rules (always on): `$RECYCLE.BIN`, `System Volume Information`, `found.000`, `Thumbs.db`, `desktop.ini`, `.DS_Store`, and the app's own files.

Your own rules are per target:
- A name such as `node_modules` matches that folder anywhere.
- A path such as `Projects\old` matches from the compared folder.
- `*` and `?` work as wildcards.

## Quality of life

- Drag and drop files onto the window to copy them into the download path.
- Search, type filter and status filters.
- Tick or untick individual files before backing up.
- A totals bar shows what's ticked.
- Pause, resume and cancel, with speed and time left.
- **Minimize the progress** with the **_** button (upper right of the progress box). It shrinks to a bar at the bottom of the window (Pause, Cancel, **Show**), and the app's taskbar button fills as it goes (yellow while paused). While it runs you can look around (tabs, filters, search, History, the targets page), but nothing that starts another task or changes a target works until it finishes. A question during the task brings the progress back; when it finishes, its target page comes back with the results.
- Right-click a row: **Open PC file** or **Open backup copy (read-only)** (Find copies: **Open found copy (read-only)**), each greyed out when that side has no file; show it in Explorer on the PC or in the backup; copy the path. A backup file opens as a temporary read-only copy (in `%TEMP%\MCFileTracker-open`, cleaned up after a day), so the app that opens it can never change the backup; files over 200 MB show progress and can be cancelled.
- Drives are detected automatically when plugged in.
- Export results to CSV.
- Light, dark and system themes.
- Windows notifications when long tasks finish.
- The window size, position, column widths and sort order are remembered.

### Hotkeys

| Keys | Action |
|---|---|
| F5 | Compare / search / reload the current tab, or refresh drives |
| Ctrl+F | Search results |
| Ctrl+B | Back up ticked files |
| Ctrl+R | Restore ticked files |
| Ctrl+E | Export CSV |
| Space | Tick / untick selected rows |
| Ctrl+1 … Ctrl+7 | Switch tabs |
| Alt+← or Backspace | Back to targets |
| Ctrl+, | Settings |
| F1 | Hotkey list |

## Build and run

You need the .NET 8 SDK or newer.

- `build.cmd` builds `dist\MCFileTracker.exe`, one self-contained file.
- `dotnet run --project src\McFileTracker.App` runs it straight from source.
- `dotnet test` runs the tests. They use only generated files in temporary folders and delete them afterwards. The UI test drives the real windows headlessly. Set `MCFT_SHOTS` to a folder to save its screenshots.

App data (targets, history, logs) is stored in `%APPDATA%\MCFileTracker`. Set `MCFT_DATA_DIR` to use another folder.

## Project layout

- `src/McFileTracker.Core`: scanning, comparing, backup, restore, storage. No UI.
- `src/McFileTracker.App`: the Avalonia desktop app, styled after MC Dev Hub.
- `tests/`: core tests and the headless UI flow test.
- `QUEUE.md`: features parked for later.
