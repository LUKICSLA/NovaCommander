namespace NovaCommander.Views.Help;

/// <summary>One help topic: id (for links and F1 context), title, Segoe Fluent icon and Markdown text</summary>
internal sealed record HelpTopic(string Id, string Title, string Icon, string Markdown);

/// <summary>
/// The built-in user guide (Help window, F1). Markdown subset: # headings, paragraphs, - and 1. lists, | tables |,
/// > [!TIP] / [!NOTE] / [!IMPORTANT] / [!WARNING] / [!CAUTION] callouts, **bold**, *italic*, `code`,
/// [links](topic:id#heading) and https:// links
/// </summary>
internal static class HelpContent
{
    public static readonly IReadOnlyList<HelpTopic> Topics =
    [
        new("welcome", "Welcome", "\uE80F", """
# Welcome to Nova Commander

Nova Commander is a fast dual-pane file manager for Windows. The two panels show two folders side by side, so you can copy, move and compare files between them without juggling windows.

## Quick start

1. **Tab** switches between the left and the right panel. The active panel has the highlighted frame.
2. **Enter** opens a folder, a file or an archive, **Backspace** goes up one level.
3. Select files with **Insert** or **Space** (Space also calculates the size of a folder).
4. **F5** copies and **F6** moves the selected files to the folder in the other panel. **F7** creates a folder, **F8** deletes to the Recycle Bin.
5. Can't find a command? Press **Ctrl+Shift+P** for the command palette and type a few letters of what you want, or press **F9** for the menu with all commands.

> [!TIP]
> Everything has a keyboard shortcut, but the mouse works too: double-click to open, drag and drop between the panels, right-click for the context menu. The buttons at the bottom of the window are the function keys F1 to F9.

## Where to find things

- **Help** (F1, or the question mark in the title bar) - this guide. F1 opens the topic for what you are doing right now, in every window.
- **Command palette** (Ctrl+Shift+P, or the search field in the title bar) - every command by name, with its shortcut.
- **Menu** (F9, or the button at the top left) - all commands sorted into groups.
- **Settings** (Ctrl+, or the gear in the title bar) - theme, copying, file index, external programs, your own shortcuts and tools. See [Settings](topic:settings).
- **Command line** - below the panels. See [Command line and terminal](topic:command-line).

## Topics in this guide

- [Panels, tabs and navigation](topic:panels) and [Selecting files](topic:selecting)
- [Copy, move and delete](topic:file-operations) and [Renaming](topic:renaming)
- [Viewer and editor](topic:viewer-editor)
- [File index and instant search](topic:search) and [Find files and duplicates](topic:find-files)
- [Archives](topic:archives), [FTP, FTPS and SFTP](topic:network), [Git](topic:git), [Subversion](topic:svn)
- [Checksums](topic:checksums) and [Compare, synchronize, replace](topic:compare-sync)
- [Shelf, tidy up and smart folders](topic:organize) and [More tools](topic:tools)
- [Keyboard shortcuts](topic:shortcuts) and [Troubleshooting](topic:troubleshooting)
"""),

        new("panels", "Panels, tabs and navigation", "\uE8A9", """
# Panels, tabs and navigation

## The two panels

Each panel shows one folder. **Tab** switches the active panel, and most commands work on the active panel, with the other panel as the target (copy, move, compare).

- **Enter** opens the item under the cursor, **Backspace** or **Ctrl+PgUp** goes up.
- **Alt+Left** / **Alt+Right** go back and forward, **Alt+Up** goes to the parent folder.
- **Ctrl+Left** / **Ctrl+Right** open the folder under the cursor (or the current folder) in the left / right panel.
- **Ctrl+U** swaps the panels, **Ctrl+=** shows the same folder in the other panel.
- **Ctrl+R** refreshes, **Ctrl+H** shows or hides hidden files.
- The icon in the path bar shows where you are: a drive, an archive, a server or search results.

## Path box and tab completion

**Ctrl+L** (or **Alt+D**) puts the cursor in the path box. Type a path and press Enter. **Tab** completes folder names - press it again to cycle through the matches, **Shift+Tab** goes back.

## Tabs

Both panels have tabs: **Ctrl+T** opens a new tab, **Ctrl+W** closes it (or middle-click the tab), **Ctrl+Tab** / **Ctrl+Shift+Tab** switch tabs. Your tabs are restored on the next start.

## Workspaces

**Alt+W** saves the tabs of both panels under a name (for example *Project* or *Photos*) and switches between whole layouts in one step.

## Go to folder

**Ctrl+G** lists folders you have opened before, ranked by how often and how recently you used them. Type a few letters and press Enter. With the [file index](topic:search) on, folders you have never opened are offered too.

## Favorite folders and history

- **Ctrl+D** - favorite folders, including saved servers.
- **Alt+Down** - folder history of the active panel.

## Quick filter and jump to a file

- **Ctrl+F** filters the list while you type; `*` and `?` work as wildcards. **Esc** clears the filter.
- Start typing a name in the list to jump to the first file that begins with those letters.

## Branch view

**Ctrl+B** lists every file from all subfolders in a single list - handy to copy all files out of a folder tree, or to sort them all by size or date.

## Folder sizes

**Space** on a folder selects it and calculates its size. **Alt+Shift+Enter** calculates the sizes of all folders in the panel at once. With the file index on, the Size column shows folder sizes immediately.

## Thumbnails and quick view

- **Ctrl+Shift+T** switches the panel between details and large thumbnails of images, videos and documents.
- **Ctrl+Q** turns the other panel into a quick view that follows the cursor. See [Viewer and editor](topic:viewer-editor).

## Command palette

**Ctrl+Shift+P** finds any command by name and shows its shortcut. You can change shortcuts in [Settings](topic:settings#keyboard-shortcuts).
"""),

        new("selecting", "Selecting files", "\uE8B3", """
# Selecting files

Most commands work on the **selected** files. If nothing is selected, they work on the file under the cursor.

## Selecting with the keyboard and mouse

- **Insert** selects the file under the cursor and moves down.
- **Space** does the same and also calculates the size of a selected folder.
- **Ctrl+A** selects all, **Ctrl+Shift+A** deselects all, `Num *` inverts the selection.
- **Esc** clears the selection (or the filter, or leaves search results first).
- With the mouse: Ctrl+click and Shift+click work as in File Explorer.

## Select by mask

**Num +** selects and **Num -** deselects files by a mask, for example `*.jpg`. Several masks are separated with `;`, and masks after `|` are excluded:

| Mask | Selects |
|---|---|
| `*.jpg` | all JPG files |
| `*.cs;*.xaml` | all .cs and .xaml files |
| `report*` | everything that starts with "report" |

Example with an exclusion: `*.cs;*.xaml | *.g.cs` selects all .cs and .xaml files except generated .g.cs files.

**Alt+Num +** selects all files with the same extension as the file under the cursor.

## Compare folders

**Shift+F2** compares the folders in both panels and selects files that are newer or exist on one side only. Then copy them with F5 to bring both folders up to date. For a full two-way comparison use [Synchronize folders](topic:compare-sync#synchronize-folders).

## Color labels

Mark files and folders with a color: **Ctrl+1** ... **Ctrl+7** (red, orange, yellow, green, blue, purple, gray), **Ctrl+0** removes the label.

- A colored dot appears next to the name.
- Labels follow files you rename or move in Nova Commander.
- **Ctrl+Shift+0** lists all labeled files - or only one color - across all folders.
"""),

        new("file-operations", "Copy, move and delete", "\uE8C8", """
# Copy, move and delete

## Copy and move

**F5** copies and **F6** moves the selected files to the folder in the other panel. The dialog lets you change the target and options:

- **Add to queue** - the transfer starts only after the previously queued ones finish. Queued transfers don't compete for the same disk, which is usually faster on hard drives and network drives.
- **Verify copied files** - every copy is read again straight from the disk and compared with the source (xxHash64). A copy that doesn't match is removed and reported, and the source of a move is kept.

Small files are copied in parallel, very large files skip the system cache, and moves on the same drive are instant. With a hard drive on either side, fewer files are copied at once so the disk does not seek between files.

When a file already exists, choose to overwrite, overwrite older, or skip - once or for all.

## Progress, pause and notifications

- Each running operation has a card with progress and a **pause** button. **Ctrl+Alt+P** pauses or resumes all of them at once.
- Progress is also shown on the taskbar button (yellow when paused, red with errors).
- An operation longer than 10 seconds that finishes while Nova Commander is in the background shows a Windows notification. Click it to bring the window back.

## RAM buffer for large files

With the RAM buffer on ([Settings -> General](topic:settings#general)), files of 16 MB and more are read into memory in large blocks and written from there. Within one hard drive the buffer is filled first and then flushed, so the disk does not seek back and forth. The progress line shows how full the buffer is.

There is only one buffer for the whole app: when several transfers run at the same time, only one of them uses it and the others copy the usual way, so memory use never goes above the size you set. The buffer is also made smaller when free memory is low (at least 1 GB or 15 % of RAM always stays free), and it is released about 15 seconds after the last copy.

## Clipboard

**Ctrl+C** / **Ctrl+X** put the selected files on the clipboard and **Ctrl+V** pastes files copied anywhere in Windows, with progress, pause and undo. Pasting into the same folder creates `name (2).ext`. An image on the clipboard (for example a screenshot) is saved as a PNG file, text as a TXT file.

## Drag and drop

Drag files between the panels and to or from File Explorer. Drop onto a folder to copy into it.

## Delete

| Key | Action |
|---|---|
| F8 or Del | move to the Recycle Bin |
| Shift+F8 or Shift+Del | delete permanently |
| Alt+Del | secure delete: overwrites the content (1 or 3 passes) and the name |

> [!CAUTION]
> Permanent and secure delete can't be undone, and securely deleted files can't be recovered by any tool.

## Undo

**Ctrl+Z** undoes the last operations: rename, new folder, move (items are moved back) and copy (the copies go to the Recycle Bin). Up to 50 steps are remembered.

## More file commands

- **F7** creates a folder, **Shift+F7** creates a folder and moves the selected items into it.
- **Ctrl+Shift+F5** creates symbolic or hard links.
- **Split and combine** files into `.001`, `.002`, ... parts with a `.crc` file (command palette); the CRC32 is checked when combining.
- **Ctrl+Shift+C** copies the full paths, **Ctrl+Alt+C** the names of the selected files.
- When a file is in use, the error message names the program that holds it. See [Which program is using the file](topic:tools#which-program-is-using-the-file).
"""),

        new("renaming", "Renaming", "\uE8AC", """
# Renaming

## Rename one file

**F2** (or **Shift+F6**) renames the file under the cursor right in the list. Enter confirms, Esc cancels. In a Subversion working copy the rename uses `svn move`, so the history is kept.

## Multi-rename

**Ctrl+M** renames all selected files at once. The live preview shows the new names and warns about name clashes before anything changes, and the whole rename can be undone with **Ctrl+Z**. Even swaps (a -> b, b -> a) work.

The new name is built from a **name mask** and an **extension mask**:

| Mask | Meaning |
|---|---|
| `[N]` | the original name (without extension) |
| `[N2-5]` | characters 2 to 5 of the name |
| `[N3,4]` | 4 characters starting at the 3rd |
| `[N-3]` | the last 3 characters |
| `[E]` | the original extension |
| `[C]` | counter; `[C:3]` with 3 digits (001, 002, ...) |
| `[P]` | name of the parent folder |
| `[Y]` `[M]` `[D]` | year, month, day of the file date |
| `[h]` `[m]` `[s]` | hour, minute, second |
| `[YMD]` / `[hms]` | the date / time combined |

Example: name mask `Holiday [C:3]` and extension mask `[E]` turns `IMG_4711.jpg`, `IMG_4712.jpg` into `Holiday 001.jpg`, `Holiday 002.jpg`.

On top of the masks you can **search and replace** (also with regular expressions), change the **letter case** and set the counter's start, step and number of digits.
"""),

        new("viewer-editor", "Viewer and editor", "\uE890", """
# Viewer and editor

## Viewer

**F3** opens the file under the cursor in the viewer. **Ctrl+Q** shows a quick view in the other panel that follows the cursor as you move.

- **Images** with zoom - `Z` switches between fit and 100 %, Ctrl + mouse wheel zooms. Formats Windows can show, such as HEIC or WebP, work too.
- **Text** with syntax highlighting (C#, XML, JSON, JavaScript, PowerShell, Python, SQL, C++, Markdown, SQF and more) and line numbers. Find with `Ctrl+F`, next / previous with `F3` / `Shift+F3`, `W` wraps lines. The encoding is detected automatically and can be changed (UTF-8, UTF-16, Windows and DOS code pages). *Load whole file* shows big logs completely.
- **Binary files** in a hex view.
- **Audio and video** playback.
- **Archives** - their contents. **Folders** - their size and largest items.
- **PDF, Office documents** and other files - the Windows preview image.

## Editor

**F4** opens a text file in the built-in editor: syntax highlighting, line numbers, find (`Ctrl+F`), word wrap (`Alt+Z`) and the current line highlighted.

Files are saved in their original encoding (with or without BOM, also Windows code pages - you are offered UTF-8 if a character can't be stored), through a temporary file, so a failed save never leaves a half-written file.

- F4 on a file **inside an archive** (ZIP, PBO, 7Z) saves it back into the archive when you close the editor.
- F4 on a file **on a server** offers to upload your changes when you close the editor.

> [!TIP]
> Prefer your own editor? Set it in [Settings -> External programs](topic:settings#external-programs). Leave the field empty to use the built-in one.
"""),

        new("search", "File index and instant search", "\uE721", """
# File index and instant search

The **file index** keeps a list of all files on your fixed drives in memory, so searches finish while you type and folder sizes are known right away. It works without administrator rights, stays up to date while Nova Commander runs and is saved on exit, so it is ready immediately at the next start.

## Search in the panel

**Ctrl+E** opens a search box at the top of the panel, and the results replace the file list while you type. They are ordinary files: copy, move, delete, rename, pack, label or open them with the usual keys.

- A *Folder* column shows where each file is; the status bar shows the number of matches and how long the search took.
- *This folder only* limits the search to the folder you started from.
- **Down** or **Enter** jumps into the results, **Esc** takes you back to the folder.

## Instant search window

**Ctrl+Shift+E** opens a separate search window. **Enter** goes to the file, **Ctrl+Enter** opens it, and *Show in panel* puts all results into a panel. Tick *Only in the current folder* to limit the search.

## Search syntax

Words match parts of file names. You can combine them with filters:

| Filter | Example | Finds |
|---|---|---|
| wildcard | `*.pdf` | all PDF files |
| path part | `src\views` | files in a path containing src\views |
| `ext:` | `ext:jpg,png` | files with one of these extensions |
| `size:` | `size:>100M`, `size:<1K` | bigger / smaller files |
| `modified:` | `modified:today`, `modified:<7d`, `modified:>1y` | changed today, within 7 days, more than a year ago |
| `folder:` | `folder: build` | only folders |
| `file:` | `file: readme` | only files |

Time units for `modified:` are `m`, `h`, `d`, `w`, `mo` and `y`.

## Largest and recent files

- **Ctrl+Shift+B** - the 500 largest files below the current folder.
- **Ctrl+Shift+R** - the 500 most recently changed files below the current folder ("where did I save that?").
- **Empty folders here** (command palette) - empty folders below the current folder, ready for F8.

## Disk usage

**Ctrl+Alt+U** shows what takes up the space, folder by folder, with size bars and percentages. Double-click to go deeper, **Backspace** to go up. With the index it is instant; without it the folders are measured on the fly.

## Index management

- *Turn file index on / off* and *Rebuild file index* are in the command palette; drives and options are in [Settings -> File index](topic:settings#file-index).
- On the first start on NTFS, the file names are read straight from the drive's master file table, which takes seconds. Windows asks once for administrator rights for this; if you say no, the normal scan is used.
- Scanning runs with low CPU and disk priority, and while Nova Commander copies or moves files, the index waits and applies the changes afterwards.
- The index needs roughly 80-100 MB of memory per million files.

See also [Smart folders](topic:organize#smart-folders) and [Duplicate files](topic:find-files#duplicate-files).
"""),

        new("find-files", "Find files and duplicates", "\uE71E", """
# Find files and duplicates

## Find files

**Alt+F7** opens the search window. Unlike the [instant search](topic:search), it reads the folders directly, so it also finds text **inside** files and works on network drives and folders outside the index.

- **Search in** - one or more folders, separated with `;`.
- **Name** - a mask (`*.cs;*.xaml`) or a regular expression.
- **Containing text** - search in file contents.
- **Size and date** limits, for example a minimal size of `10M`.

Searching uses all CPU cores. Send the results to a panel to copy, delete or pack them.

## Duplicate files

There are two ways to find files with identical content:

- **Duplicate files here** (command palette) - below the current folder. With the file index on, files of the same size are found instantly; only those are compared, first by their first 64 KB and then completely.
- **Find duplicates** in the Alt+F7 window - in any folders: files are compared by size, then by a fast hash of their beginning and end, and only real candidates are read completely.

The results open with the oldest copy of each file left unselected and all other copies selected, and the status bar shows how much space you can free. Press **F8** to move the extra copies to the Recycle Bin.

> [!TIP]
> Check the selection before you delete - the oldest copy is not always the one you want to keep.
"""),

        new("archives", "Archives", "\uF012", """
# Archives

## Browse archives

Press **Enter** on an archive to open it like a folder; **Ctrl+PgDn** tries to open any file as an archive. Supported: ZIP, 7Z, RAR (including RAR5), TAR, TAR.GZ, TAR.BZ2, TAR.XZ, GZ, BZ2, XZ and PBO. Copy files out with **F5** or view them with **F3**.

## Change archives in place

ZIP, PBO and 7Z archives can be changed directly: copy files in with **F5**, delete (**F8**), rename (**F2**), create folders (**F7**) and edit a file with **F4** - it is saved back when you close the editor. All changes of one operation are written into a temporary copy, which replaces the archive only when it is complete.

> [!NOTE]
> 7Z editing needs 7-Zip (https://www.7-zip.org). RAR, TAR and password-protected archives are read-only.

## Extract

**Alt+F9** extracts the selected archives, optionally each into its own folder. Solid 7Z and RAR archives are extracted in one pass, which is much faster than file by file. Password-protected 7Z and RAR archives ask for the password.

## Pack

**Alt+F5** packs the selected files to ZIP, TAR, TAR.GZ, TAR.BZ2 or PBO. With 7-Zip installed you also get **7Z** (best compression) and **password-protected 7Z or ZIP** (AES-256; 7Z also hides the file names).

Entries that point outside the target folder ("zip slip") are skipped when extracting.
"""),

        new("network", "FTP, FTPS and SFTP", "\uE774", """
# FTP, FTPS and SFTP

**Ctrl+N** opens the list of connections (also the network button in the title bar). Add a server, then connect - it opens directly in the active panel, and **Ctrl+Shift+F** disconnects.

## Working on a server

Copy, move, delete, rename, create folders and preview files just like on a local drive. **F4** on a server file opens it in the editor and offers to upload your changes when you close it. A dropped connection is re-established automatically.

## FTP and FTPS

- Passive mode (EPSV / PASV), servers behind NAT, Unix and Windows/IIS listings.
- Explicit or implicit TLS (FTPS).

## SFTP

- Log in with a password or a private key (OpenSSH or PuTTY format).
- The server key is checked on the first connect and remembered. If it changes later, you are asked again before anything is sent.

## Saved passwords

Passwords are encrypted with Windows DPAPI, so only your Windows account can read them. Saved servers also appear in the favorite folders (**Ctrl+D**).
"""),

        new("git", "Git", "\uE8AD", """
# Git

In any folder inside a Git repository, the panel shows the Git status. It needs Git for Windows, which is found automatically.

## Status in the panel

The *VCS* column marks files as modified (M), added (A), deleted (D), untracked (?) and conflicted (C), and folders with changes inside. The status bar shows the branch, how many commits are waiting to be pushed or pulled, and the number of changed files.

## Commands

| Command | Shortcut |
|---|---|
| Changed files - all changes of the repository in one panel | Ctrl+Alt+G |
| Compare with last commit | Ctrl+Alt+D |
| Commit (all changes or only staged ones) | Ctrl+Shift+K |
| Pull (fast-forward only) | Ctrl+Shift+U |
| Stage, discard changes, fetch, switch branch | right-click menu or command palette |

The Subversion shortcuts do the Git equivalent inside a Git repository.

> [!NOTE]
> Git never asks for a password in the background. For private remotes use the Git credential manager. The Git status can be turned off in [Settings -> External programs](topic:settings#external-programs).
"""),

        new("svn", "Subversion (SVN)", "\uE8F1", """
# Subversion (SVN)

Nova Commander works with SVN working copies through the `svn.exe` command-line client. It is found automatically on PATH or in TortoiseSVN (with "command line client tools"), SlikSVN or VisualSVN; you can also set it with **SVN -> Path to svn.exe** in the menu.

## Status in the panel

The SVN column shows modified (M), added (A), deleted (D), conflicted (C), unversioned (?), missing (!), ignored (I) and external (X) items. Folders with changes inside are marked as modified. The status bar shows the revision, branch and number of changes.

## Update

**Ctrl+Shift+U** updates the working copy and reports conflicts.

## Commit

**Ctrl+Shift+K** opens the commit window: pick the files, reuse previous messages and double-click a file to see its diff. Unversioned files you tick are added and missing files removed automatically.

## Log

**Ctrl+Shift+L** shows the revisions with search and changed paths. Double-click a file to see what changed in that revision.

## More commands

- **Ctrl+Alt+D** compares a file with BASE.
- *Working copy changes*, add, revert, delete, mark as resolved, `svn:ignore`, cleanup, checkout, copy URL and the TortoiseSVN repository browser are in the menu and the command palette.
- **F2** on a versioned file uses `svn move`, so its history is kept.

If the server asks for a user name and password, you are prompted, and SVN can remember them securely. HTTPS servers with an untrusted certificate can be trusted for the current session.
"""),

        new("checksums", "Checksums", "\uE73E", """
# Checksums

## Create checksums

**Ctrl+Shift+H** calculates checksums of the selected files: CRC32, MD5, SHA-1, SHA-256, SHA-512 and xxHash64. All chosen algorithms are calculated in a single pass over each file, with several files processed in parallel.

Save them as `.md5`, `.sha1`, `.sha256`, `.sha512`, `.sfv` or `.xxh64` - one file for all, or one per file. The files work with common tools such as `md5sum` and `sha256sum`.

> [!TIP]
> Paste a hash (for example from a download page) and Nova Commander tells you which file matches.

## Verify checksums

Put the cursor on a checksum file and press **Ctrl+Shift+V**. GNU (`hash *file`), BSD (`SHA256 (file) = hash`) and SFV formats are understood. Files that don't match or are missing are listed.
"""),

        new("compare-sync", "Compare, synchronize, replace", "\uE9D5", """
# Compare, synchronize, replace

## Compare file contents

**Ctrl+Shift+D** compares two local files side by side: the file under the cursor with the file of the same name in the other panel (or the file under the cursor there), or two selected files. Jump between changes with **F7** / **Shift+F7**, or show the changes only. Binary files are compared byte by byte.

## Synchronize folders

**Ctrl+Shift+S** compares the folders in both panels, including subfolders, by date and size or by content. Each file shows a direction button (-> or <-) - click it to change what happens with that file, then press **Synchronize**. The checkboxes above the list filter what is shown, and *Compare contents* compares by xxHash instead of date and size.

> [!WARNING]
> Check the directions before you start: a file copied the wrong way overwrites the newer version.

For a quick look at what differs, [Compare folders](topic:selecting#compare-folders) (Shift+F2) is often enough.

## Find and replace in files

**Ctrl+Alt+R** replaces text in the selected files and folders: plain text or regular expressions (with `$1` groups), match case, whole words and file masks.

- A preview shows every changed line before anything is written.
- Encoding, BOM and line endings are kept, binary files are skipped.
- **Ctrl+Z** restores the original files.
"""),

        new("organize", "Shelf, tidy up and smart folders", "\uE7BF", """
# Shelf, tidy up and smart folders

## Shelf

The shelf collects files from many folders before you do something with them all at once.

1. Select files and press **Alt+S** to put them on the shelf. Nothing is copied yet.
2. Go to other folders and add more.
3. **Alt+Shift+S** shows the shelf in a panel: copy (F5), move (F6), pack (Alt+F5), label or delete everything at once. *Copy shelf here* / *Move shelf here* (command palette) put it all into the current folder.

The shelf is remembered between sessions and follows files you rename or move in Nova Commander.

## Tidy up a folder

**Ctrl+Alt+T** sorts the loose files of the current folder into subfolders **by type** (Images, Documents, Videos, Music, Archives, Programs, Code, Fonts, Other), **by month** (2026-12, 2026-11, ...) or **by extension** - great for Downloads or a camera folder.

You see a summary before anything moves. Existing folders are reused, name clashes get a number, hidden files, shortcuts and unfinished downloads stay where they are, and **Ctrl+Z** puts everything back.

## Smart folders

A smart folder is a saved search that opens in a panel like a normal folder and always shows the current matches from the [file index](topic:search) - for example *Documents changed this week* or *Big videos (over 1 GB)*.

- **Ctrl+Alt+F** lists your smart folders.
- To make one, search with **Ctrl+E**, then choose *Save current search as a smart folder* in the command palette. With *This folder only* ticked, the smart folder keeps that folder as its scope.

## Folder snapshots

*Folder snapshot: save the state of this folder* (command palette) remembers what is in a folder. Later, *Folder snapshot: what changed since the snapshot* shows what is new, changed or removed - for example what an installer, an update or a build wrote. New and changed files open as a list you can work with.

## Workspaces

**Alt+W** saves the tabs of both panels under a name and restores them later. See [Panels, tabs and navigation](topic:panels#workspaces).
"""),

        new("tools", "More tools", "\uE90F", """
# More tools

## Attributes and dates

**Alt+A** changes the attributes (read-only, archive, hidden, system) and the modified date - optionally also the creation date - of the selected files, and can apply the change to the contents of folders too. A partially checked attribute is left unchanged.

## Which program is using the file

**Ctrl+Alt+L** lists the programs that keep the selected files open and can end them - useful when a file can't be deleted or moved.

## Previous versions

**Alt+Shift+H** lists older versions of the selected file from Windows shadow copies (System Restore points and backup tools) - only the versions that differ. View them (F3), compare them (Ctrl+Shift+D) or copy one back (F5). On `..` it lists older versions of the whole folder, so you can get back files deleted since. No administrator rights needed.

## Windows context menu

**Shift+F10** (or *More options* in the right-click menu) opens the same menu as in File Explorer, with *Open with*, *Send to* and entries added by other programs.

## Custom tools

Run your own commands on the current file, the selection or the folder. Set them up in [Settings -> Custom tools](topic:settings#custom-tools) and run them with their shortcut or with **Alt+X**.

## Terminal

**Ctrl+`** opens a terminal in the current folder. See [Command line and terminal](topic:command-line).

## Arma 3

PBO files, binarized configs and the Arma 3 Tools are supported. See [Arma 3](topic:arma).
"""),

        new("command-line", "Command line and terminal", "\uE756", """
# Command line and terminal

The command line below the panels runs commands in the folder of the active panel.

| Key | Action |
|---|---|
| Enter | run the command in a new console that stays open (`cmd /k`) |
| Shift+Enter | run it and close the console when it ends (`cmd /c`) |
| Up / Down | browse the command history |
| Tab / Shift+Tab | complete file and folder names |
| Ctrl+Enter (in the panel) | insert the name of the file under the cursor |
| Ctrl+Shift+Enter (in the panel) | insert its full path |

`cd path` changes the folder of the active panel instead of starting a console.

**Ctrl+`** opens a terminal in the current folder.
"""),

        new("arma", "Arma 3", "\uE943", """
# Arma 3

## PBO files

PBO files open like folders, extract (**Alt+F9**) and pack (**Alt+F5**). The prefix from the PBO header appears as `$PBOPREFIX$`, so an extracted addon can be packed again as it was. PBOs can also be changed in place - see [Archives](topic:archives#change-archives-in-place). Compressed entries of old PBOs are unpacked; EBO files are recognized but can't be opened.

## Configs and scripts

- Binarized configs - `config.bin`, binarized `.rvmat`, `mission.sqm` - are shown as readable text in the viewer (F3), also inside PBOs. *Debinarize config* saves them as `.cpp`.
- SQF and configs get syntax highlighting in the viewer and the editor.

## Arma 3 Tools

With the free Arma 3 Tools from Steam (found automatically) you also get:

- `.paa` textures in the viewer,
- *Binarize config* (CfgConvert, with `#include` and `#define`),
- PNG / TGA <-> PAA conversion (ImageToPAA),
- PBO signing and key pairs (DSSignFile, DSCreateKey).

The Arma commands appear in the command palette when Arma 3 Tools are installed, or when you turn them on in [Settings -> External programs](topic:settings#external-programs).
"""),

        new("settings", "Settings", "\uE713", """
# Settings

Open Settings with **Ctrl+,** or the gear in the title bar. F1 in the Settings window opens the part of this topic for the section you are in.

## General

- Theme and accent color, hidden files.
- **Verify copies by default** and how many files are processed at once (1-2 for hard drives, 8+ for fast SSDs; hard drives are limited automatically).
- **RAM buffer for large files** and its size (at most a quarter of the installed memory). See [Copy, move and delete](topic:file-operations#ram-buffer-for-large-files).
- **Log** - daily text files with every finished operation and unexpected errors; old logs are deleted after 30 days (adjustable).
- **Notifications** when a long operation finishes in the background.
- Automatic updates and the update channel. See [Updates and logs](topic:updates).

## File index

Turn the index on or off, choose the drives, fast first indexing on NTFS, folder sizes from the index, and how often the saved index is checked at startup. See [File index and instant search](topic:search).

## External programs

Paths to `svn.exe`, 7-Zip and Arma 3 Tools (found automatically when installed), your own editor for F4 (empty = the built-in one), the Git status on or off, and the Arma 3 commands on or off.

## Keyboard shortcuts

Give any command your own shortcut. Default shortcuts keep working unless you assign them to another command.

## Custom tools

Add your own commands with a name, program, arguments and an optional shortcut. The arguments can use placeholders:

| Placeholder | Replaced with |
|---|---|
| `%P` | the current folder |
| `%T` | the folder in the other panel |
| `%F` | the file under the cursor (full path) |
| `%N` | its name |
| `%E` | its name without extension |
| `%S` | all selected files, quoted |
| `%%` | a percent sign |

Example: program `code`, arguments `"%F"` opens the file under the cursor in your editor.

## Where settings are stored

Settings are stored in `%AppData%\NovaCommander\settings.json` and saved safely, so they survive a crash.

## Portable mode

Put an empty file named `portable.txt` next to `NovaCommander.exe`, and all settings and the file index are kept in a `Data` folder beside the program - handy for a USB stick.
"""),

        new("updates", "Updates and logs", "\uE895", """
# Updates and logs

## Updates

Nova Commander checks for new versions automatically. When one is available, an **Update** button appears in the title bar - click it to download the update and restart. *Check for updates* in the menu checks right away. Small delta updates are used when possible.

Choose the update channel in [Settings -> General](topic:settings#general):

- **Stable** - tested releases.
- **Nightly** - built automatically every night when there are changes. Newer features, but less tested.

Switching back from Nightly to Stable offers the newest stable version even though its number is lower.

## What's new

After an update, the changes of the new version are shown once. **Help -> What's new** in the menu shows them any time.

## Logs

The log (on by default) writes daily text files with every finished operation - what, where, how many files, size, time, average speed and failed items - and unexpected errors with details. *Open log* and *Show log folder in panel* are in the menu and the command palette.

> [!TIP]
> When something goes wrong, the log usually says why. Attach it when you report a problem.
"""),

        new("shortcuts", "Keyboard shortcuts", "\uE765", """
# Keyboard shortcuts

You can change any of these in [Settings -> Keyboard shortcuts](topic:settings#keyboard-shortcuts). The command palette (Ctrl+Shift+P) shows the current shortcut of every command.

## Function keys

| Key | Action |
|---|---|
| F1 | help for what you are doing |
| F2 / Shift+F6 | rename |
| Shift+F2 | compare folders |
| F3 | view |
| F4 | edit |
| F5 / F6 | copy / move to the other panel |
| Alt+F5 / Alt+F9 | pack / extract |
| Ctrl+Shift+F5 | create link |
| F7 / Shift+F7 | new folder / move selection into a new folder |
| Alt+F7 | find files and duplicates |
| F8 / Shift+F8 | delete to Recycle Bin / permanently |
| F9 | menu |
| Shift+F10 | Windows context menu |

## Navigation

| Key | Action |
|---|---|
| Tab | switch panel |
| Enter / Backspace | open / go up |
| Alt+Left / Alt+Right / Alt+Up | back / forward / parent folder |
| Alt+Down | folder history |
| Ctrl+Left / Ctrl+Right | open in the left / right panel |
| Ctrl+L or Alt+D | edit the path |
| Ctrl+G | go to folder |
| Ctrl+D | favorite folders |
| Ctrl+T / Ctrl+W / Ctrl+Tab | new tab / close tab / next tab |
| Alt+W | workspaces |
| Ctrl+U / Ctrl+= | swap panels / same folder in the other panel |
| Ctrl+B | branch view |
| Ctrl+Q | quick view in the other panel |
| Ctrl+Shift+T | thumbnails / details |
| Ctrl+R / Ctrl+H | refresh / hidden files |
| Alt+T | light / dark theme |

## Selection

| Key | Action |
|---|---|
| Insert / Space | select (Space also calculates the size) |
| Ctrl+A / Ctrl+Shift+A | select / deselect all |
| Num + / Num - / Num * | select / deselect by mask / invert |
| Alt+Num + | select the same extension |
| Ctrl+1 ... Ctrl+7 / Ctrl+0 | color label / remove label |
| Ctrl+Shift+0 | labeled files |
| Ctrl+F | quick filter |

## Files

| Key | Action |
|---|---|
| Ctrl+C / Ctrl+X / Ctrl+V | copy / cut / paste |
| Del / Shift+Del / Alt+Del | Recycle Bin / permanent / secure delete |
| Ctrl+Z | undo |
| Ctrl+M | multi-rename |
| Alt+A | attributes and dates |
| Alt+Enter | properties |
| Alt+Shift+Enter | calculate all folder sizes |
| Ctrl+Shift+C / Ctrl+Alt+C | copy full paths / names |
| Alt+S / Alt+Shift+S | add to shelf / show shelf |
| Ctrl+Alt+P | pause / resume all operations |

## Search and tools

| Key | Action |
|---|---|
| Ctrl+E / Ctrl+Shift+E | search in the panel / instant search window |
| Ctrl+Shift+B / Ctrl+Shift+R | largest / recently changed files here |
| Ctrl+Alt+U | disk usage |
| Ctrl+Alt+F | smart folders |
| Ctrl+Alt+T | tidy up this folder |
| Ctrl+Shift+H / Ctrl+Shift+V | create / verify checksums |
| Ctrl+Shift+D | compare file contents |
| Ctrl+Shift+S | synchronize folders |
| Ctrl+Alt+R | find and replace in files |
| Ctrl+Alt+L | which program is using the file |
| Alt+Shift+H | previous versions |
| Ctrl+N / Ctrl+Shift+F | connect / disconnect server |
| Ctrl+` | terminal here |
| Alt+X | custom tools |
| Ctrl+Shift+P | command palette |
| Ctrl+, | settings |

## Git and SVN

| Key | Action |
|---|---|
| Ctrl+Alt+G | Git: changed files |
| Ctrl+Shift+U | update / pull |
| Ctrl+Shift+K | commit |
| Ctrl+Shift+L | SVN log |
| Ctrl+Alt+D | compare with BASE / last commit |
"""),

        new("troubleshooting", "Troubleshooting", "\uE9CE", """
# Troubleshooting

### A file can't be deleted, moved or renamed.

Another program has it open. The error message names the program; you can also press **Ctrl+Alt+L** to see and end it. See [Which program is using the file](topic:tools#which-program-is-using-the-file).

### Copying to a hard drive is slow.

Lower the number of files processed at once in [Settings -> General](topic:settings#general) (1-2 for hard drives), turn on the RAM buffer, and use *Add to queue* so big transfers don't run at the same time.

### Instant search doesn't find a file.

The file index covers fixed drives only and may still be scanning after the first start. For network drives or text inside files use [Find files](topic:find-files) (Alt+F7). If results look outdated, run *Rebuild file index* from the command palette.

### Folder sizes are empty.

Without the file index, sizes are calculated on demand: press **Space** on a folder or **Alt+Shift+Enter** for all folders.

### I can't change an archive.

RAR, TAR and password-protected archives are read-only, and 7Z editing needs 7-Zip. See [Archives](topic:archives).

### The SVN or Git column is missing.

Nova Commander needs `svn.exe` or Git for Windows. Check the paths in [Settings -> External programs](topic:settings#external-programs).

### A server connection fails.

Check the host, port, user name and the encryption (FTP, explicit or implicit TLS, SFTP) in the connection list (**Ctrl+N**). For SFTP with a key, check the key format (OpenSSH or PuTTY).

### A shortcut does nothing.

It may be assigned to another command, or used by another program. Check [Settings -> Keyboard shortcuts](topic:settings#keyboard-shortcuts), or run the command from the palette (Ctrl+Shift+P).

### Something else is wrong.

Open the log (*Open log* in the command palette) - it shows what happened. You can report problems on GitHub: https://github.com/LUKICSLA/NovaCommander/issues
"""),
    ];

    /// <summary>The topic with this id, or the first topic</summary>
    public static HelpTopic Get(string id) => Topics.FirstOrDefault(t => t.Id == id) ?? Topics[0];

    /// <summary>Help target for a tool window by its type name (F1 in that window)</summary>
    public static string TopicForWindow(string typeName) => typeName switch
    {
        "SearchWindow" => "find-files",
        "IndexSearchWindow" => "search#instant-search-window",
        "DiskUsageWindow" => "search#disk-usage",
        "ChecksumWindow" => "checksums",
        "SyncWindow" => "compare-sync#synchronize-folders",
        "DiffWindow" => "compare-sync#compare-file-contents",
        "ReplaceWindow" => "compare-sync#find-and-replace-in-files",
        "MultiRenameWindow" => "renaming#multi-rename",
        "AttributesWindow" => "tools#attributes-and-dates",
        "ConnectionsWindow" => "network",
        "SvnCommitWindow" => "svn#commit",
        "SvnLogWindow" => "svn#log",
        "EditorWindow" => "viewer-editor#editor",
        "QuickViewWindow" => "viewer-editor#viewer",
        "SettingsWindow" => "settings",
        "CommandPaletteWindow" => "panels#command-palette",
        "WhatsNewWindow" => "updates#what-s-new",
        _ => "welcome",
    };
}
