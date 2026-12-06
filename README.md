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
- **Everything in one place.** Archives, FTP/SFTP servers, checksums, folder sync, file comparison, multi-rename and Subversion are built in.
- **Keyboard first, mouse friendly.** Every action has a shortcut, and the command palette (`Ctrl+Shift+P`) finds any feature by name.
- **Looks good.** A clean, modern interface with gradient accents and a dark or light theme (`Alt+T`).
- **Updates itself.** New versions are delivered automatically, including small delta updates.

## Installation

1. Open the [Releases](https://github.com/LUKICSLA/NovaCommander/releases) page.
2. Download **`NovaCommander-win-Setup.exe`** from the latest release and run it.
3. Nova Commander is installed for your user account (no administrator rights needed) and starts right away.

When a new version is available, an **Update** button appears in the title bar. Click it to download the update and restart.

**Requirements:** Windows 10 or Windows 11, 64-bit. Everything else is included in the installer.

## Getting started

| To… | Press |
|---|---|
| Switch between the left and right panel | `Tab` |
| Open a folder, file or archive | `Enter` |
| Go up one level | `Backspace` |
| Select files | `Insert` or `Space` (Space also calculates folder size) |
| Copy / move selected files to the other panel | `F5` / `F6` |
| Create a folder | `F7` |
| Delete to the Recycle Bin | `F8` or `Del` |
| Find any command | `Ctrl+Shift+P` (command palette) or `F9` (menu) |

Tip: the command line below the panels runs commands in the current folder, and `cd <path>` changes the active panel's folder.

## Features

### Panels and navigation
- **Tabs** in both panels (`Ctrl+T` new, `Ctrl+W` close, `Ctrl+Tab` next, middle-click to close). Your tabs are restored on the next start.
- **Favorite folders** (`Ctrl+D`), including saved servers, **folder history** (`Alt+Down`), and back / forward (`Alt+Left` / `Alt+Right`).
- **Branch view** (`Ctrl+B`) lists every file from all subfolders in a single list.
- **Quick filter** (`Ctrl+F`, supports `*` and `?`) and jump-to-file by typing its first letters.
- **Select by mask** (`Num +` / `Num -`, e.g. `*.cs;*.xaml | *.g.cs`), select the same extension (`Alt+Num +`), invert selection (`Num *`).
- **Compare folders** (`Shift+F2`) selects newer and unique files in both panels.
- The icon in the path bar shows where you are: a drive, an archive, a server or search results.

### Working with files
- **Copy and move** with parallel processing of small files. Very large files skip the system cache, and moves on the same drive are instant.
- When a file already exists, choose to overwrite, overwrite older, skip – once or for all.
- **Recycle Bin or permanent delete**, plus **secure delete** (`Alt+Del`) that overwrites the content (1 or 3 passes) and the file name.
- **Multi-rename** (`Ctrl+M`) with name masks (`[N] [N2-5] [N3,4] [N-3] [E] [C] [C:3] [P] [YMD] [hms]`), search & replace (also with regular expressions), letter case and a counter. The live preview checks for name clashes, the rename can be **undone**, and even swaps like a↔b work.
- **Attributes and dates** (`Alt+A`), optionally for all subfolders.
- **Symbolic and hard links** (`Ctrl+Shift+F5`).
- **Split and combine files** into `.001`, `.002`, … parts with a `.crc` file; the CRC32 is verified when combining.
- **Drag & drop** between the panels and to or from File Explorer. Drop onto a folder to copy into it.

### Checksums (`Ctrl+Shift+H` to create, `Ctrl+Shift+V` to verify)
- CRC32, MD5, SHA-1, SHA-256, SHA-512 and **xxHash64**.
- All selected algorithms are calculated in a **single pass** over each file, with several files processed in parallel.
- Save as `.md5`, `.sha1`, `.sha256`, `.sha512`, `.sfv` or `.xxh64` – one file for all, or one per file. The files are compatible with common tools such as `md5sum` and `sha256sum`.
- **Paste a hash** (for example from a download page) and Nova Commander tells you which file matches.
- Verification understands GNU (`hash *file`), BSD (`SHA256 (file) = hash`) and SFV formats.

### Archives
- Browse **ZIP, TAR and TAR.GZ** files like folders: press `Enter` on an archive (`Ctrl+PgDn` forces opening as ZIP) and copy files out with `F5`.
- **Pack** (`Alt+F5`) to ZIP / TAR / TAR.GZ and **extract** (`Alt+F9`), optionally each archive into its own folder.
- Protected against "zip slip": entries pointing outside the target folder are skipped.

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
- Requires the `svn.exe` command-line client, found automatically on PATH or in TortoiseSVN (with "command line client tools"), SlikSVN or VisualSVN. You can also set the path in the menu: **SVN → Path to svn.exe**.

### Tools
- **Find files** (`Alt+F7`) by name mask or regular expression, by content, size and date – in several folders at once (separate them with `;`). Searching uses all CPU cores, and results can be sent to a panel for further work.
- **Find duplicates** quickly: files are compared by size first, then by a fast hash of their beginning and end, and only real candidates are read completely. One click selects all duplicates except the oldest copy, so you can delete them with `F8`.
- **Synchronize folders** (`Ctrl+Shift+S`) by date and size or by content; change the direction for each file with a click.
- **Compare file contents** (`Ctrl+Shift+D`) with a side-by-side text diff, navigation between changes (`F7` / `Shift+F7`) and a "changes only" view. Binary files are compared byte by byte.
- **Quick view** (`F3`) for images, text and hex.
- **Command line** under the panels: `Enter` runs `cmd /k`, `Shift+Enter` runs `cmd /c`, `Ctrl+Enter` inserts the file name, `Up` / `Down` browse the history.

## Keyboard shortcuts

| Key | Action | Key | Action |
|---|---|---|---|
| `Tab` | switch panel | `Ctrl+T` / `Ctrl+W` | new / close tab |
| `Enter` | open (also archives) | `Ctrl+Tab` | next tab |
| `Backspace` | go up one level | `Ctrl+D` | favorite folders |
| `Insert` / `Space` | select (Space also calculates size) | `Alt+Down` | folder history |
| `F2` / `Shift+F6` | rename | `Ctrl+M` | multi-rename |
| `Shift+F2` | compare folders | `Ctrl+B` | branch view |
| `F3` | quick view | `Alt+F7` | find files / duplicates |
| `F4` | edit | `Ctrl+Shift+S` | synchronize folders |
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

## Settings

Settings are stored in `%AppData%\NovaCommander\settings.json` and saved safely, so they survive a crash. Useful options:

- **`Parallelism`** – how many files are processed at once. For hard drives (HDD) use 1–2, for fast NVMe SSDs 8 or more.
- **`UpdateFeed`** – where updates come from. The default is this GitHub repository; it can also be another GitHub repository, a web server URL or a shared folder with Velopack release files.

Dates and numbers follow your Windows regional settings.

## Under the hood

| Area | How it stays fast |
|---|---|
| Folder listing | `FileSystemEnumerable` with a 64 KB buffer and no `FileInfo` objects; runs off the UI thread and can be cancelled |
| File list | virtualized `ListView` – only the visible rows are rendered, even with 100,000 items |
| Icons | a dedicated STA thread with a per-extension cache |
| Copying | `CopyFileEx`, parallel small files, unbuffered I/O for huge files, pre-allocated targets on remote transfers |
| Hashing | one pass for all algorithms, double buffering, optimized CRC32 (slice-by-8) and xxHash64 |
| Search | worker threads share a queue of folders through a `Channel` (work stealing) |
| UI | progress is polled about 7× per second, frozen brushes, no heavy effects in the panels |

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
Native/             Windows API calls (CopyFileEx, shell icons, Recycle Bin, DWM, hard links, natural sort)
Services/           file operations, hashing, checksums, search, multi-rename, diff, sync, settings,
                    SvnService (svn.exe with XML output), UpdateService (Velopack)
Services/Vfs/       virtual file systems: local, archives, FTP/FTPS (own client), SFTP, server profiles (DPAPI)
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
git tag v2.2.0
git push origin v2.2.0
```

Alternatively, go to **Actions → Release → Run workflow** and enter a version number. The workflow builds a self-contained app, writes release notes from the commits since the previous tag, creates a delta package against the previous version and uploads everything to GitHub Releases. Versions with a suffix, such as `2.2.0-beta.1`, are published as pre-releases. The **Build** workflow checks every push and pull request to `production`.

To build an installer locally:

```powershell
.\build\release.ps1 -Version 2.2.0
# or build and publish to GitHub Releases:
.\build\release.ps1 -Version 2.2.0 -GithubRepo https://github.com/LUKICSLA/NovaCommander -Token $env:GITHUB_TOKEN
```

The installer and update packages are written to the `Releases` folder.

### App icon

`Assets/icon.svg` (large sizes) and `Assets/icon-small.svg` (a simplified drawing for 16–32 px) are the sources for `Assets/NovaCommander.ico`, which contains 10 sizes from 16 to 256 px. The icon is used for the executable, windows, the taskbar, the installer and the title bar logo.
