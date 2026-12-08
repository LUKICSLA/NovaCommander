<p align="center">
  <img src="Assets/logo-64.png" width="64" height="64" alt="Nova Commander logo">
</p>

<h1 align="center">Nova Commander</h1>

<p align="center">
  A fast, modern dual-pane file manager for Windows 10 and 11.<br>
  Multithreaded, light on resources, with dark and light themes.
</p>

---

## Why Nova Commander?

- **Two panels, side by side.** Copy, move and compare files between folders without juggling windows.
- **Fast on any hardware.** Folder listings, copying, searching and hashing run on background threads and use all CPU cores, so the window never freezes – even in folders with 100,000 files.
- **Instant search.** A built-in file index finds any file on your drives while you type (`Ctrl+E`, right in the panel) and shows folder sizes immediately.
- **Safe, controllable copying.** Pause and resume any operation, queue big transfers one after another, and verify copies by re-reading them from disk.
- **Everything in one place.** Archives, FTP/SFTP servers, checksums, folder sync, file comparison, multi-rename, Git and Subversion are built in.
- **Smart helpers.** Collect files from many folders on a shelf, tidy up a messy Downloads folder with one command, open saved searches like folders and find duplicates in seconds.
- **Keyboard first, mouse friendly.** Every action has a shortcut, and the command palette (`Ctrl+Shift+P`) finds any feature by name.
- **Help built in.** `F1` opens a searchable user guide at the topic for the window or panel you are in.
- **Looks good.** A clean, modern interface with gradient accents and a dark or light theme (`Alt+T`).
- **Updates itself.** New versions are delivered automatically, including small delta updates – choose the tested *Stable* channel or the automatic *Nightly* builds.

## Installation

1. Open the [Releases](https://github.com/LUKICSLA/NovaCommander/releases) page.
2. Download **`NovaCommander-win-Setup.exe`** from the latest release and run it.
3. Nova Commander is installed for your user account (no administrator rights needed) and starts right away.

When a new version is available, an **Update** button appears in the title bar. Click it to download the update and restart.

**Requirements:** Windows 10 or Windows 11, 64-bit. Everything else is included in the installer.

## Getting started

| To... | Press |
|---|---|
| Switch between the left and right panel | `Tab` |
| Open a folder, file or archive | `Enter` |
| Go up one level | `Backspace` |
| Select files | `Insert` or `Space` (Space also calculates folder size) |
| Copy / move selected files to the other panel | `F5` / `F6` |
| Create a folder | `F7` |
| Delete to the Recycle Bin | `F8` or `Del` |
| Find any command | `Ctrl+Shift+P` (command palette) or `F9` (menu) |
| Open the built-in user guide | `F1` (opens the topic for what you are doing) |

Tip: the command line below the panels runs commands in the current folder, and `cd <path>` changes the active panel's folder.

## Features

### Panels and navigation
- **Tabs** in both panels (`Ctrl+T` new, `Ctrl+W` close, `Ctrl+Tab` next, middle-click to close). Your tabs are restored on the next start.
- **Go to folder** (`Ctrl+G`): type a few letters and jump to any folder you have opened before. The list is ranked by how often and how recently you used each folder, so the right one is usually at the top. With the file index on, folders you have never opened are offered too.
- **Color labels:** mark files and folders with `Ctrl+1` ... `Ctrl+7` (red, orange, yellow, green, blue, purple, gray; `Ctrl+0` removes). A colored dot appears next to the name, labels follow files you rename or move in Nova Commander, and `Ctrl+Shift+0` lists all labeled files – or only one color – across all folders.
- **Tab completion:** press `Tab` in the path box or the command line to complete folder and file names (press again to cycle, `Shift+Tab` goes back).
- **Workspaces** (`Alt+W`): save the tabs of both panels under a name (e.g. *Project*, *Photos*) and switch between whole layouts in one step.
- **Folder sizes at a glance:** with the file index on, the Size column shows the size of every folder as soon as you open its parent, so sorting by size works right away.
- **Favorite folders** (`Ctrl+D`), including saved servers, **folder history** (`Alt+Down`), and back / forward (`Alt+Left` / `Alt+Right`).
- **Branch view** (`Ctrl+B`) lists every file from all subfolders in a single list.
- **Quick filter** (`Ctrl+F`, supports `*` and `?`) and jump-to-file by typing its first letters.
- **Select by mask** (`Num +` / `Num -`, e.g. `*.cs;*.xaml | *.g.cs`), select the same extension (`Alt+Num +`), invert selection (`Num *`).
- **Compare folders** (`Shift+F2`) selects newer and unique files in both panels.
- The icon in the path bar shows where you are: a drive, an archive, a server or search results.

### Working with files
- **Copy and move** with parallel processing of small files. Very large files skip the system cache, and moves on the same drive are instant. With a hard drive on either side, fewer files are copied at once (one at a time within one hard drive), so the disk does not seek between files.
- **Progress on the taskbar button** for all running operations (yellow when paused, red with errors), and a **Windows notification** when an operation longer than 10 seconds finishes while Nova Commander is in the background – click it to bring the window back (Settings → General).
- **RAM buffer for large files** (Settings → General): files of 16 MB and more are read into memory in large blocks and written from there. Reading and writing overlap; within one hard drive (also between two of its partitions) the buffer is filled first and then flushed, so the disk does not seek back and forth. The progress line shows how full the buffer is. The buffer size is adjustable (capped at a quarter of the installed memory).
- **Log** (Settings → General, on by default): daily text files in the settings folder under `Logs` with every finished operation (what, where, how many files, size, time, average speed, failed items), the speed of each large-file copy – with the RAM buffer also how busy reading and writing were, so you can see which drive is the bottleneck – and unexpected errors with details. Old logs are deleted after 30 days (adjustable). *Open log* and *Show log folder in panel* are in the command palette.
- **Pause and resume** any running operation with the pause button on its card, or all of them at once with `Ctrl+Alt+P` – handy when you need the disk or network for something else.
- **Operation queue:** choose *Add to queue* in the copy / move dialog and the transfer starts only after the previously queued ones finish. Queued transfers don't compete for the same disk, which is usually faster on HDDs and network drives.
- **Verify copied files:** an option in the copy / move dialog re-reads every copy straight from the disk (bypassing the cache) and compares it with the source using xxHash64. A copy that doesn't match is removed and reported, and the source of a move is kept.
- **Move into a new folder** (`Shift+F7`) creates a folder and moves the selected items into it in one step.
- **Clipboard that works with File Explorer:** `Ctrl+C` / `Ctrl+X` put the selected files on the clipboard and `Ctrl+V` pastes files copied anywhere in Windows – with progress, pause and undo. Pasting into the same folder creates `name (2).ext`. An image on the clipboard (e.g. a screenshot) is saved as a PNG file and text as a TXT file.
- **Undo** (`Ctrl+Z`) the last operations: rename, new folder, move (items are moved back) and copy (the copies go to the Recycle Bin). Up to 50 steps are remembered.
- When a file already exists, choose to overwrite, overwrite older, skip – once or for all.
- **Recycle Bin or permanent delete**, plus **secure delete** (`Alt+Del`) that overwrites the content (1 or 3 passes) and the file name.
- **Multi-rename** (`Ctrl+M`) with name masks (`[N] [N2-5] [N3,4] [N-3] [E] [C] [C:3] [P] [YMD] [hms]`), search & replace (also with regular expressions), letter case and a counter. The live preview checks for name clashes, the rename can be **undone**, and even swaps like a <-> b work.
- **Attributes and dates** (`Alt+A`), optionally for all subfolders.
- **Symbolic and hard links** (`Ctrl+Shift+F5`).
- **Split and combine files** into `.001`, `.002`, ... parts with a `.crc` file; the CRC32 is verified when combining.
- **Drag & drop** between the panels and to or from File Explorer. Drop onto a folder to copy into it.

### Checksums (`Ctrl+Shift+H` to create, `Ctrl+Shift+V` to verify)
- CRC32, MD5, SHA-1, SHA-256, SHA-512 and **xxHash64**.
- All selected algorithms are calculated in a **single pass** over each file, with several files processed in parallel.
- Save as `.md5`, `.sha1`, `.sha256`, `.sha512`, `.sfv` or `.xxh64` – one file for all, or one per file. The files are compatible with common tools such as `md5sum` and `sha256sum`.
- **Paste a hash** (for example from a download page) and Nova Commander tells you which file matches.
- Verification understands GNU (`hash *file`), BSD (`SHA256 (file) = hash`) and SFV formats.

### Archives
- Browse archives like folders – **ZIP, 7Z, RAR (including RAR5), TAR, TAR.GZ, TAR.BZ2, TAR.XZ, GZ, BZ2, XZ and PBO**: press `Enter` on an archive (`Ctrl+PgDn` tries to open any file as an archive) and copy files out with `F5`.
- **Change archives in place** – ZIP, PBO and 7Z (7Z needs [7-Zip](https://www.7-zip.org)): copy files in with `F5`, delete (`F8`), rename (`F2`), create folders (`F7`) and edit a file with `F4` – it is saved back into the archive when you close the editor. All changes of one operation are written at once into a temporary copy, which replaces the archive only when it is complete. RAR, TAR and password-protected archives stay read-only.
- **Password-protected** 7z and RAR archives: Nova Commander asks for the password when you open or extract them.
- **Extract** (`Alt+F9`), optionally each archive into its own folder. Solid 7z and RAR archives are extracted in one pass, which is much faster than file by file.
- **Pack** (`Alt+F5`) to ZIP, TAR, TAR.GZ, TAR.BZ2 and PBO – and, if [7-Zip](https://www.7-zip.org) is installed, to **7Z** (best compression) and **password-protected 7Z or ZIP** (AES-256; 7Z also hides the file names).
- Protected against "zip slip": entries pointing outside the target folder are skipped.

### Arma 3
- **PBO files** open like folders, extract (`Alt+F9`) and pack (`Alt+F5`) – the prefix from the PBO header appears as `$PBOPREFIX$`, so an extracted addon can be packed again as it was. Compressed entries of old PBOs are unpacked; EBO files (protected official content) are recognized but can't be opened.
- **Binarized configs** – `config.bin`, binarized `.rvmat`, `mission.sqm` – are shown as readable config text in the viewer (`F3`), also inside PBOs, and *Debinarize config* saves them as `.cpp`.
- **SQF and configs** get syntax highlighting in the viewer and the editor.
- With the free **Arma 3 Tools** from Steam (found automatically): `.paa` textures in the viewer, *Binarize config* (CfgConvert, with `#include` and `#define`), PNG / TGA ↔ PAA conversion (ImageToPAA), PBO signing and key pairs (DSSignFile, DSCreateKey).
- The Arma commands appear in the command palette when Arma 3 Tools are installed, or when you turn them on in Settings → External programs.

### Network: FTP, FTPS and SFTP (`Ctrl+N`)
- A server opens directly in a panel; copy, move, delete, rename, create folders and preview files just like on a local drive.
- Press `F4` on a server file to edit it – when you close the editor, Nova Commander offers to upload your changes.
- FTP supports passive mode (EPSV/PASV), servers behind NAT, Unix and Windows/IIS listings, and explicit or implicit TLS. A dropped connection is re-established automatically.
- SFTP works with a password or a private key (OpenSSH or PuTTY). The server key is checked on first connect and remembered.
- Saved passwords are **encrypted with Windows DPAPI**, so only your Windows account can read them.

### Subversion (SVN)
- **Status right in the panel**: an SVN column shows modified (M), added (A), deleted (D), conflicted (C), unversioned (?), missing (!), ignored (I) and external (X) items. Folders with changes inside are marked as modified. The status bar shows the revision, branch and number of changes.
- **Update** (`Ctrl+Shift+U`) reports conflicts. **Commit** (`Ctrl+Shift+K`) lets you pick files, reuse previous messages and see a diff with a double-click; unversioned files are added and missing files removed automatically.
- **Log** (`Ctrl+Shift+L`) with revisions, search and changed paths; double-click a file to see what changed in that revision.
- **Compare with BASE** (`Ctrl+Alt+D`), a list of all **working copy changes**, add, revert, delete, mark as resolved, `svn:ignore`, cleanup, checkout, copy URL and the TortoiseSVN repository browser.
- Renaming a versioned file (`F2`) uses `svn move`, so its history is kept.
- If the server asks for a user name and password, you are prompted, and SVN can remember them securely. HTTPS servers with an untrusted certificate can be trusted for the current session.
- Requires the `svn.exe` command-line client, found automatically on PATH or in TortoiseSVN (with "command line client tools"), SlikSVN or VisualSVN. You can also set the path in the menu: **SVN -> Path to svn.exe**.

### Git
- **Status right in the panel** for any folder inside a Git repository: the *VCS* column marks modified (M), added (A), deleted (D), untracked (?) and conflicted (C) files, and folders with changes inside. The status bar shows the branch, how many commits are waiting to be pushed or pulled, and the number of changed files.
- **Changed files** (`Ctrl+Alt+G`) lists everything that changed in the repository in one panel – review, copy, pack or delete the files directly.
- **Compare with last commit** (`Ctrl+Alt+D`), **stage**, **discard changes**, **commit** (`Ctrl+Shift+K`, all changes or only staged ones), **pull** (`Ctrl+Shift+U`, fast-forward only), **fetch** and **switch branch** – from the right-click menu or the command palette. The SVN shortcuts do the Git equivalent inside a Git repository.
- Requires Git for Windows (found automatically). Git never asks for a password in the background; for private remotes use the Git credential manager. Turn the Git status off in *Settings -> External programs*.

### Shelf: collect files from anywhere
- Press `Alt+S` to put the selected files and folders on the **shelf**, then go to other folders and add more. Nothing is copied yet.
- `Alt+Shift+S` shows the shelf in a panel: copy (`F5`), move (`F6`), pack (`Alt+F5`), label or delete everything at once. *Copy shelf here* / *Move shelf here* (command palette) put it all into the current folder.
- The shelf is remembered between sessions and follows files you rename or move in Nova Commander.

### Tidy up a folder (`Ctrl+Alt+T`)
- Sorts the loose files of the current folder into subfolders **by type** (Images, Documents, Videos, Music, Archives, Programs, Code, Fonts, Other), **by month** (2026-12, 2026-11...) or **by extension**. Great for Downloads or a camera folder.
- You see a summary before anything moves. Existing folders are reused, name clashes get a number, hidden files, shortcuts and unfinished downloads stay where they are, and `Ctrl+Z` puts everything back.

### Smart folders (`Ctrl+Alt+F`)
- A smart folder is a saved search that opens in a panel like a normal folder and always shows the current matches from the file index – for example *Documents changed this week*, *Photos from the last 30 days* or *Big videos (over 1 GB)*.
- Search with `Ctrl+E`, then choose *Save current search as a smart folder* in the command palette. With *This folder only* ticked, the smart folder keeps that folder as its scope.

### Duplicate files in seconds
- **Duplicate files here** (command palette) finds files with identical content below the current folder. With the file index on, files of the same size are found instantly; only those are compared, first by their first 64 KB and then completely.
- The results open in a panel with the oldest copy of each file left unselected and all other copies selected, and the status bar shows how much space you can free. Press `F8` to move the extra copies to the Recycle Bin.

### File index and instant search
- **Search in the panel** (`Ctrl+E`): a search box opens at the top of the panel and the results replace the file list while you type. They are ordinary files: copy, move, delete, rename, pack, label or open them with the usual keys. A *Folder* column shows where each file is, the status bar shows the exact number of matches and how long the search took, and *This folder only* limits the search to the folder you started from. `Down` or `Enter` jumps into the results, `Esc` takes you back to the folder.
- **Instant search window** (`Ctrl+Shift+E`) shows results while you type – usually in a few milliseconds, even with millions of files. Words match file names; you can also use `*.pdf`, path parts like `src\views`, `ext:jpg,png`, `size:>100M`, `size:<1K`, `folder:` and `file:`. Tick *Only in the current folder* to limit the search.
- `Enter` goes to the file, `Ctrl+Enter` opens it, and *Show in panel* puts all results into a panel for copying, deleting or packing.
- **Largest files here** (`Ctrl+Shift+B`) lists the 500 biggest files below the current folder, sorted by size.
- **Recently changed files here** (`Ctrl+Shift+R`) lists the 500 most recently modified files below the current folder – handy for "where did I save that?".
- **Disk usage** (`Ctrl+Alt+U`) shows what takes up the space, folder by folder, with size bars and percentages. Double-click to go deeper, `Backspace` to go up. With the index it is instant; without it the folders are measured on the fly.
- **Empty folders here** (command palette) lists empty folders below the current folder, ready to be deleted with `F8`.
- More search filters: `modified:today`, `modified:<7d` (changed within 7 days), `modified:>1y` (older than a year); units `m`, `h`, `d`, `w`, `mo`, `y`.
- **Fast first start on NTFS:** when there is no saved index yet, Nova Commander reads the list of all file names straight from the drive's master file table, which takes seconds instead of minutes. Windows asks once for administrator rights for this; if you say no, the normal scan is used. Search works right away, folder sizes follow after the normal scan in the background. You can turn this off in *Settings -> File index*.
- The index covers all fixed drives, works without administrator rights and stays up to date while Nova Commander runs. It is saved regularly and on exit, so it is ready immediately at the next start; a quiet background check then picks up changes made in the meantime.
- It stays out of your way: scanning runs with low CPU **and disk** priority, hard drives (HDD) are read by a single thread to avoid slow head seeks, and while Nova Commander copies, moves or extracts files the index waits and applies all changes in one batch afterwards. Large batches of outside changes are handled per folder, not per file.
- It uses roughly 80-100 MB of memory per million files. Turn it off or rebuild it from the command palette (*Turn file index on / off*, *Rebuild file index*).

### Tools
- **Find files** (`Alt+F7`) by name mask or regular expression, by content, size and date – in several folders at once (separate them with `;`). Searching uses all CPU cores, and results can be sent to a panel for further work.
- **Find duplicates** quickly: files are compared by size first, then by a fast hash of their beginning and end, and only real candidates are read completely. One click selects all duplicates except the oldest copy, so you can delete them with `F8`.
- **Synchronize folders** (`Ctrl+Shift+S`) by date and size or by content; change the direction for each file with a click.
- **Find and replace in files** (`Ctrl+Alt+R`) in the selected files and folders: plain text or regular expressions (with `$1` groups), match case, whole words and file masks. A preview shows every changed line before anything is written; encoding, BOM and line endings are kept, binary files are skipped, and `Ctrl+Z` restores the originals.
- **Compare file contents** (`Ctrl+Shift+D`) with a side-by-side text diff, navigation between changes (`F7` / `Shift+F7`) and a "changes only" view. Binary files are compared byte by byte.
- **Viewer** (`F3`) and **quick view in the other panel** (`Ctrl+Q`, follows the cursor as you move):
  - images with zoom (`Z` toggles fit / 100 %, `Ctrl` + mouse wheel zooms), including formats Windows can show such as HEIC or WebP,
  - text with syntax highlighting (C#, XML, JSON, JavaScript, PowerShell, Python, SQL, C++, Markdown, SQF and more) and line numbers, find (`Ctrl+F`, `F3` / `Shift+F3`), line wrapping (`W`), encoding choice (UTF-8, UTF-16, Windows and DOS code pages; detected automatically) and *Load whole file* for big logs,
  - hex view for binary files, audio and video playback, the contents of archives, the size and largest items of folders, and the Windows preview image of PDFs, Office documents and other files.
- **Built-in editor** (`F4`) with the same syntax highlighting, line numbers, find (`Ctrl+F`), word wrap (`Alt+Z`) and the current line highlighted. Files are saved in their original encoding (with or without BOM, also Windows code pages – you are offered UTF-8 if a character can't be stored), through a temporary file, so a failed save never leaves a half-written file. Prefer your own editor? Set it in Settings → External programs.
- **Previous versions** (`Alt+Shift+H`) of the selected file from Windows shadow copies (System Restore points and backup tools) – only the versions that differ, ready to view (`F3`), compare (`Ctrl+Shift+D`) or copy back (`F5`). On `..` it lists older versions of the whole folder, so you can get back files that were deleted since. No administrator rights needed.
- **Folder snapshots** (command palette): save the state of a folder, and later see what is new, what changed and what was removed – for example what an installer, an update or a build wrote. New and changed files open as a list you can work with; removed items can be copied to the clipboard.
- **Thumbnails view** (`Ctrl+Shift+T`) shows large previews of images, videos and documents instead of the list; thumbnails load in the background only for what is visible.
- **Windows context menu** (`Shift+F10` or *More options* in the right-click menu) – the same menu as in File Explorer, with *Open with*, *Send to* and entries added by other programs.
- **Custom tools** (`Alt+X`) – run your own commands on the current file, the selection or the folder (set them up in Settings).
- **Calculate all folder sizes** (`Alt+Shift+Enter`) in the current panel at once, in parallel. Then sort by size to see what takes up the space.
- **Which program is using the file** (`Ctrl+Alt+L`) lists the programs that keep the selected files open and can end them. When a copy, move, delete or rename fails because a file is in use, the error message names the program too.
- **Command line** under the panels: `Enter` runs `cmd /k`, `Shift+Enter` runs `cmd /c`, `Ctrl+Enter` inserts the file name, `Up` / `Down` browse the history.

## Keyboard shortcuts

| Key | Action | Key | Action |
|---|---|---|---|
| `F1` | help for what you are doing | `Ctrl+Shift+E` | instant search window |
| `Tab` | switch panel | `Ctrl+T` / `Ctrl+W` | new / close tab |
| `Enter` | open (also archives) | `Ctrl+Tab` | next tab |
| `Backspace` | go up one level | `Ctrl+D` | favorite folders |
| `Insert` / `Space` | select (Space also calculates size) | `Alt+Down` | folder history |
| `F2` / `Shift+F6` | rename | `Ctrl+M` | multi-rename |
| `Shift+F2` | compare folders | `Ctrl+B` | branch view |
| `F3` | quick view | `Alt+F7` | find files / duplicates |
| `F4` | edit (built-in editor) | `Ctrl+Shift+S` | synchronize folders |
| `F5` / `F6` | copy / move | `Ctrl+Shift+D` | compare contents |
| `F7` | new folder | `Ctrl+Shift+H` | create checksums |
| `F8` / `Del` | delete to Recycle Bin | `Ctrl+Shift+V` | verify checksums |
| `Shift+F8` / `Shift+Del` | delete permanently | `Alt+F5` / `Alt+F9` | pack / extract |
| `Alt+Del` | secure delete | `Ctrl+N` / `Ctrl+Shift+F` | connect / disconnect server |
| `F9` | menu | `Ctrl+Shift+P` | command palette |
| `Num +` / `Num -` | select / deselect by mask | `Alt+A` | attributes and date |
| `Ctrl+A` / `Ctrl+Shift+A` | select / deselect all | `Ctrl+Shift+F5` | create link |
| `Ctrl+F` | filter | `Ctrl+U` | swap panels |
| `Ctrl+L` | edit path | `Ctrl+=` | same folder in other panel |
| `Ctrl+Left` / `Ctrl+Right` | open in left / right panel | `Ctrl+R` | refresh |
| `Ctrl+Shift+C` / `Ctrl+Alt+C` | copy full paths / names | `Ctrl+H` | hidden files |
| ``Ctrl+` `` | terminal here | `Alt+T` | light / dark theme |
| `Ctrl+Shift+U` | SVN update | `Ctrl+Shift+K` | SVN commit |
| `Ctrl+Shift+L` | SVN log | `Ctrl+Alt+D` | SVN compare with BASE |
| `Ctrl+G` | go to folder | `Shift+F7` | move selection into a new folder |
| `Alt+Shift+Enter` | calculate all folder sizes | `Ctrl+Alt+L` | which program is using the file |
| `Ctrl+Alt+P` | pause / resume all operations | `Ctrl+Z` | undo last operation |
| `Ctrl+E` | search in the panel (file index) | `Ctrl+Shift+B` | largest files here |
| `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | copy / cut / paste (File Explorer compatible) | `Ctrl+Alt+U` | disk usage |
| `Ctrl+Shift+R` | recently changed files here | `Alt+W` | workspaces |
| `Ctrl+Q` | quick view in the other panel | `Ctrl+Shift+T` | thumbnails / details |
| `Shift+F10` | Windows context menu | `Alt+X` | custom tools |
| `Ctrl+,` | settings | `Ctrl+Alt+R` | find and replace in files |
| `Ctrl+1` ... `Ctrl+7` / `Ctrl+0` | color label / remove | `Ctrl+Shift+0` | labeled files |
| `Esc` | leave panel search | | |
| `Alt+S` | add to shelf | `Alt+Shift+S` | show shelf |
| `Ctrl+Alt+T` | tidy up this folder | `Ctrl+Alt+F` | smart folders |
| `Ctrl+Alt+G` | Git: changed files | `Ctrl+Alt+D` | compare with BASE / last commit |

## Settings

Open **Settings** with `Ctrl+,` or the gear button in the title bar:

- **General** – theme, accent color (violet, blue, teal, green, orange, pink, red), hidden files, verify copies by default, how many files are processed at once (1–2 for hard drives, 8+ for fast SSDs; hard drives are limited automatically), the RAM buffer for large files, the log, notifications, automatic updates, the update channel (*Stable* or *Nightly*) and the update source.
- **File index** – turn it on or off, choose drives, fast first indexing on NTFS, folder sizes from the index, and how often the saved index is checked at startup.
- **External programs** – paths to `svn.exe`, 7-Zip and Arma 3 Tools (found automatically when installed), your own editor for `F4` (empty = the built-in one), and the Arma 3 commands on or off.
- **Keyboard shortcuts** – give any command your own shortcut. Default shortcuts keep working unless you assign them to another command.
- **Custom tools** – add your own commands (your editor, a script, a converter) with a name, program, arguments and an optional shortcut.

Settings are stored in `%AppData%\NovaCommander\settings.json` and saved safely, so they survive a crash.

**Portable mode:** put an empty file named `portable.txt` next to `NovaCommander.exe` and all settings and the file index are kept in a `Data` folder beside the program – handy for a USB stick.

Dates and numbers follow your Windows regional settings.

### Update channels

- **Stable** – tested releases (`vX.Y.Z` tags, `release.yml`).
- **Nightly** – built automatically every night by `.github/workflows/nightly.yml`, only when there are new commits on `production`. Versions look like `1.0.2-nightly.20261208.15` (the next patch after the newest stable version), are published as GitHub pre-releases in the Velopack channel `nightly`, and only the last 10 are kept. Run it by hand from *Actions → Nightly → Run workflow*.
- Switching back from Nightly to Stable offers the newest stable version even though it is lower than the installed nightly.

## Under the hood

| Area | How it stays fast |
|---|---|
| Folder listing | `FileSystemEnumerable` with a 64 KB buffer and no `FileInfo` objects; runs off the UI thread and can be cancelled |
| File list | virtualized `ListView` – only the visible rows are rendered, even with 100,000 items |
| Icons | a dedicated STA thread with a per-extension cache |
| Copying | `CopyFileEx`, parallel small files, unbuffered I/O for huge files, pre-allocated targets on remote transfers |
| Hashing | one pass for all algorithms, double buffering, optimized CRC32 (slice-by-8) and xxHash64 |
| Search | worker threads share a queue of folders through a `Channel` (work stealing) |
| File index | names read from the NTFS master file table on the first start, parallel scan in Windows background mode (low CPU and I/O priority, one thread on HDDs), compact in-memory tables searched on all cores, hash lookup in large folders, live updates batched during file operations, binary cache saved in the background |
| Duplicates | size groups straight from the index, then xxHash64 of the first 64 KB, full hash only for files that still match |
| Git | one `git status --porcelain` call per folder change, parsed in the background; no polling |
| UI | progress is polled about 7 times per second, frozen brushes, no heavy effects in the panels |

## Building from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and Windows. Visual Studio 2022 is optional.

```powershell
git clone https://github.com/LUKICSLA/NovaCommander.git
cd NovaCommander
dotnet run -c Release          # or open NovaCommander.sln in Visual Studio
```

Updates are only active in an installed copy; when you run the app from Visual Studio, the update check is skipped.

### Project structure

```
Program.cs          entry point (starts Velopack, then the WPF app)
Native/             Windows API calls (CopyFileEx, shell icons and thumbnails, Explorer context menu, Recycle Bin, DWM, hard links, natural sort)
Services/           file operations, hashing, checksums, search, multi-rename, diff, sync, settings,
                    SvnService (svn.exe with XML output), GitService (git.exe porcelain status), file index,
                    shelf, tidy up, duplicate finder, UpdateService (Velopack)
Services/Vfs/       virtual file systems: local, archives (ZIP/TAR built in, 7z/RAR/bz2/xz via SharpCompress), FTP/FTPS (own client), SFTP, server profiles (DPAPI)
ViewModels/         panels, tabs and the main command registry
Views/              main window, file panel, dialogs and tool windows
Themes/             Dark.xaml and Light.xaml (color palettes), Controls.xaml (styles)
Assets/             app icon (SVG sources, .ico, logo)
build/release.ps1   local release build with Velopack
.github/workflows/  continuous build and automated releases
```

### Publishing a release

Releases are built and published by GitHub Actions:

```powershell
git tag v1.0.5
git push origin v1.0.5
```

Alternatively, go to **Actions -> Release -> Run workflow** and enter a version number. The workflow builds a self-contained app, writes release notes from the commits since the previous tag, creates a delta package against the previous version and uploads everything to GitHub Releases. Versions with a suffix, such as `1.1.0-beta.1`, are published as pre-releases. The **Build** workflow checks every push and pull request to `production`.

To build an installer locally:

```powershell
.\build\release.ps1 -Version 2.2.0
# or build and publish to GitHub Releases:
.\build\release.ps1 -Version 2.2.0 -GithubRepo https://github.com/LUKICSLA/NovaCommander -Token $env:GITHUB_TOKEN
```

The installer and update packages are written to the `Releases` folder.

### App icon

`Assets/icon.svg` (large sizes) and `Assets/icon-small.svg` (a simplified drawing for 16–32 px) are the sources for `Assets/NovaCommander.ico`, which contains 10 sizes from 16 to 256 px. The icon is used for the executable, windows, the taskbar, the installer and the title bar logo.
