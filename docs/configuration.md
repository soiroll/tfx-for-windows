# tfx for Windows Configuration

English | [日本語](configuration.ja.md)

tfx for Windows stores `config.toml` and `settings.json` beside `Tfx.exe`. The folder must be writable.

The main user-editable configuration file is `config.toml`. tfx creates it on startup when it does not already exist. Existing files are not overwritten.

Session state such as window placement, the last-opened paths, pinned folders, column layout, and view mode is saved automatically to `settings.json`. Use `config.toml` for hand-written preferences; use `settings.json` as app-owned state.

To carry over settings from an earlier version, close tfx and copy `config.toml` and `settings.json` from `%APPDATA%\tfx\` to the folder containing the new `Tfx.exe`. If your configuration uses `{scripts}`, copy the `scripts` folder as well.

## Application data

The executable directory also contains a `data` folder for generated data. Each location is selected when first needed. If its executable-side directory cannot be created or written to, tfx uses the corresponding per-user AppData location.

| Data | Preferred location beside `Tfx.exe` | Fallback |
| --- | --- | --- |
| PDF preview image cache (200 entries max) | `data/pdf-cache/` | `%LOCALAPPDATA%\tfx\pdf-cache` |
| Crash log | `data/logs/crash.log` | `%APPDATA%\tfx\crash.log` |
| Move/rename history | `data/logs/file-moves.jsonl` | `%LOCALAPPDATA%\tfx\logs\file-moves.jsonl` |

Existing AppData is left in place without automatic migration. New executable-side caches are built on demand. Git and user-command remembered approvals remain in their private per-user stores under `%LOCALAPPDATA%\Tfx`. WebView2 user data for the shared terminal and HTML/Markdown preview stays under `%LOCALAPPDATA%\tfx\WebView2`, because the terminal relies on trusted browser state.

Use a private, writable local folder for portable installations. Generated data may contain PDF preview images or crash details, may occupy substantial disk space, and can be included in backups or copies of the installation folder. Other users with access to the folder may read or change it. Omit generated data when distributing an installation to others. Close tfx before copying or deleting its data folder. Deleting the PDF cache causes it to be rebuilt. Keep portable installations outside generated build output directories, which can be replaced during a rebuild.

## Editing and Live Reload

The title-bar gear button opens the settings menu (**Edit config file...** / **Editor Settings...** / **Terminal Settings...**); the same entries are on the file-pane context menu. **Edit config file...** — or the `editConfig` shortcut (default `Ctrl+,`) — opens `config.toml` in an editor, chosen in this order:

1. The command configured via **Editor Settings...** (stored in `settings.json`; `{path}` in its arguments expands to the config file path, environment variables are expanded)
2. The OS association for `.toml` files
3. Notepad

tfx watches `config.toml` and re-applies it as soon as the file is saved — no restart needed. Shortcuts (including toolbar tooltips), `[colors]` / `[opacity]`, `[font]`, `[layout]`, `[openWith]`, `[[commands]]`, and the built-in terminal's colors / font restyle immediately. Configuration errors (at startup or after a reload) are listed in a dialog and in the status bar, each prefixed with its `config.toml` line number (e.g. `line 12: Invalid color for ...`); the app keeps running, with invalid values falling back to their previous / default settings.

Not applied live:

- `[startup]` — read only at launch; takes effect the next time tfx starts.
- `[terminal] shell` and background transparency (adding/removing `[terminal] background`) — applied when the terminal pane is reopened.

## Current Scope

`config.toml` supports these sections:

- Top-level `version = 1`
- `[font]`
- `[colors]`
- `[opacity]`
- `[layout]`
- `[startup]`
- `[shortcuts]`
- `[terminal]`
- `[openWith]`
- `[fileHistory]`
- `[vim]`
- `[preview]`
- `[permissions]`

The loader intentionally accepts a small TOML subset:

- Tables with `[section]` headers
- Assignments with `key = value`
- Double-quoted strings
- Arrays of double-quoted strings for startup folder/tab lists such as `leftFolders` and `rightFolders`
- Numeric font sizes, opacity values, and pane border thickness
- Quoted `#RRGGBB` colors
- `#` comments outside quoted strings

Unsupported sections and unsupported keys are ignored. Invalid values fall back to built-in defaults and surface a status warning instead of crashing the app.

## Default File

New installations create a Windows-native file like this:

```toml
version = 1

[font]
ui = "system"
mono = "monospace"
size = 13

[layout]
paneBorderThickness = 2

[fileHistory]
enabled = true
maxEntries = 100

[vim]
enabled = true

[permissions]
windowsAcl = true
showDetails = false

[preview]
fields = ["name", "kind", "size", "dimensions", "location", "created", "modified", "access", "owner", "encoding", "newline"]
hideMetadataWhenRendered = false

[shortcuts]
reload = "f5"
openTerminal = "ctrl+shift+t"
togglePreview = "ctrl+shift+p"
toggleFolderTree = "ctrl+b"
collapseFolders = "ctrl+shift+b"
toggleSplit = "ctrl+backslash"
toggleHorizontalSplit = "ctrl+shift+backslash"
swapPanes = "ctrl+shift+x"
focusSearch = "ctrl+f"
focusFilePane = "ctrl+1"
focusTerminal = "ctrl+2"
toggleHidden = "ctrl+shift+."
goBack = "alt+left"
goForward = "alt+right"
goUp = "alt+up"
openItem = "enter"
newFolder = "ctrl+shift+n"
newFile = "ctrl+n"
rename = "f2"
moveToTrash = "delete"
compressToZip = "ctrl+k"
extractZip = "ctrl+shift+e"
copyItems = "ctrl+c"
cutItems = "ctrl+x"
pasteItems = "ctrl+v"
pasteAsText = "ctrl+shift+v"
selectAll = "ctrl+a"
undoFileOperation = "ctrl+z"
redoFileOperation = "ctrl+y"

# [startup]
# layout = "single"
# preview = "restore"
# terminal = "restore"
# folderTree = "restore"
# rightFolder = "~/Downloads"
# rightFolders = ["~/Downloads", "~/Documents"]

# [terminal]
# app = "wt.exe"
# arguments = "-d {path}"

# [openWith]
# md = "code"
# pdf = "C:\\Program Files\\SumatraPDF\\SumatraPDF.exe"
```

## Keys

### `version`

Required top-level integer.

```toml
version = 1
```

Only `1` is supported.

### `[font]`

Controls the app-wide font family and base size.

```toml
[font]
ui = "system"
mono = "monospace"
size = 13
# Optional per-pane overrides (family and/or size), overriding the global mono font:
# fileList = "monospace"
# fileListSize = 12
# preview = "monospace"
# previewSize = 12
# terminal = "monospace"
# terminalSize = 12
# folderTree = "monospace"
# folderTreeSize = 12
```

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `ui` | string | `"system"` | UI font for toolbar/header/dialog-like surfaces. |
| `mono` | string | `"monospace"` | Monospaced font for the file list, folder tree, and previews. Per-pane keys below override it. |
| `size` | number | `13` | Base font size. Valid range: `8` through `40`. |
| `fileList` / `fileListSize` | string / number | (mono / `size`) | Font family / size for the file list panes. |
| `preview` / `previewSize` | string / number | (mono / `size`) | Font family / size for the text / CSV preview. |
| `terminal` / `terminalSize` | string / number | (mono / pane size) | Font family / size for the built-in terminal pane. `[terminal] font` / `fontSize` take precedence if set. |
| `folderTree` / `folderTreeSize` | string / number | (mono / `size`) | Font family / size for the folder tree. |

On Windows, `"system"` maps to `Segoe UI, Yu Gothic UI, Meiryo`. `"monospace"` maps to `Cascadia Mono, Consolas, Yu Gothic UI`. Other strings are passed to WPF as font-family names.

### `[colors]`

Overrides semantic color tokens. Values must be quoted `#RRGGBB` colors.

```toml
[colors]
fileListBackground = "#000301"
fileForeground = "#CFFFCF"
directoryForeground = "#6FFF80"
```

Windows currently maps these tokens to the nearest WPF theme resources:

| Key | Current Windows effect |
| --- | --- |
| `fileListBackground` | Main panel/list background. |
| `headerBackground` | Top toolbar, status bar, and app-background fallback. |
| `inputBackground` | Path box, text boxes, scroll tracks, and preview text/CSV background. |
| `fileListRowAlternate` | Alternating file-list and CSV rows. |
| `fileListRowHovered` | Hover background for toolbar/menu/tree surfaces. |
| `fileListRowDropTarget` | Hover fallback when `fileListRowHovered` is omitted. |
| `fileListRowSelected` | Selected row, selected icon item, selected toggle, and active-pane fallback. |
| `fileListRowSelectedForeground` | Foreground used on selected rows and selected icons. If omitted, tfx chooses black or white from the selection background. |
| `fileForeground` | Main foreground text. |
| `directoryForeground` | Accent color fallback. |
| `secondaryForeground` | Muted text. |
| `headerForeground` | Muted text fallback. |
| `titleBarBackgroundActive` | Active file-pane background. |
| `titleBarBackgroundInactive` | Inactive file-pane background. |
| `paneBorderInactive` | Default border color. |
| `paneBorderActive` | Focus border fallback. |
| `paneBorderKeyboardTarget` | Focus border color. |
| `splitHandleActive` | Accent fallback. |
| `folderTreeSelectedInactive` | Inactive tree selection background. |
| `disabledForeground` | Disabled menu/control foreground. |
| `scrollbarThumb` | Scrollbar thumb. |
| `scrollbarThumbHovered` | Scrollbar thumb on hover. |
| `scrollbarThumbDragging` | Scrollbar thumb while dragging. |

The following macOS tfx color keys are accepted by the parser but are not yet wired to dedicated WPF elements: `statusLineForegroundActive`, `statusLineForegroundInactive`, `statusLineBackground`, `folderTreeBackground`, `folderTreeForeground`, `folderTreeSelectedForeground`, `folderTreeFolderIcon`, `folderTreeSelectedActive`, `folderTreeSectionHeader`, `splitHandleIdle`, `gitModified`, `gitAdded`, `gitDeleted`, `gitRenamed`, `gitUntracked`, `gitIgnored`, and `gitConflicted`.

### `[opacity]`

Opacity values must be numbers from `0` through `1`.

```toml
[opacity]
background = 0.92
inactivePane = 0.5
disabledItem = 0.45
```

| Key | Windows behavior |
| --- | --- |
| `background` | Applies to the transparent WPF window surface so the app background can show content behind the window. |
| `inactivePane` | Applies to the inactive file-pane surface. If omitted, `background` is used. |
| `floating` | Applies to floating surfaces (context menus, the columns popup). If omitted, `max(background, 0.94)` is used so menus stay readable under a translucent theme. |
| `disabledItem` | Accepted for tfx compatibility. WPF disabled-control opacity is still defined by the application styles. |

The Space quick preview panel, which covers the file list, is always fully opaque regardless of `background`, so the list underneath does not bleed through.

When `background = 0.0`, tfx keeps a nearly invisible hit-test surface for the custom title/drag area and right-edge resize handle, so the window can still be moved and resized.

### `[layout]`

```toml
[layout]
paneBorderThickness = 2
```

`paneBorderThickness` sets the width of the pane outlines and shared dividers in device-independent pixels. Accepts numbers from `1` through `8`, defaulting to `2`. The active file pane uses the focus border color from `[colors]` (`paneBorderKeyboardTarget` or `paneBorderActive`). Each shared boundary is a single line, with a drag target at least 8 device-independent pixels wide. Changes apply when the file is saved.

### `[startup]`

Controls the pane layout used at startup.

```toml
[startup]
layout = "split"
preview = "show"
leftFolders = ["~/source", "~/Downloads"]
leftActiveTab = 0
rightFolders = ["~/Documents", "~/Desktop"]
rightActiveTab = 0
```

| Value | Behavior |
| --- | --- |
| `"single"` | Starts with one visible file pane. |
| `"split"` | Starts with two visible file panes. |
| `"restore"` | Uses the saved split/single state from `settings.json`. |

`preview` controls the preview pane used at startup:

| Value | Behavior |
| --- | --- |
| `"show"` | Starts with the preview pane visible. |
| `"hide"` | Starts with the preview pane hidden. |
| `"restore"` | Uses the saved preview-pane state from `settings.json`. |

`terminal` controls the built-in terminal pane at startup with the same `"show"` / `"hide"` / `"restore"` values. The `-t` / `-T` command-line options override it.

`folderTree` controls the left sidebar (pinned folders + folder tree) at startup with the same `"show"` / `"hide"` / `"restore"` values.

Each visible file pane restores its previously open folders, tab order and selected tab from `settings.json`. Back/Forward history and selected files are session-local. Explicit folder lists in `config.toml` override the restored tabs for the corresponding pane. A command-line folder or meaningful working directory overrides both for the left pane.

Unavailable folders are skipped. If the selected tab is unavailable, the nearest surviving tab in the original order is selected (the earlier tab on a tie). When none survive, the pane uses its saved path if available, or its usual fallback folder.

`leftFolder` / `rightFolder` open a single startup tab:

```toml
[startup]
layout = "split"
leftFolder = "~/source"
rightFolder = "~/Downloads"
```

`leftFolders` / `rightFolders` open multiple startup tabs. Invalid or missing folders are skipped. `leftActiveTab` and `rightActiveTab` are zero-based indexes in the specified lists. An omitted index defaults to zero, and an out-of-range index is clamped to the list bounds. Unavailable selected tabs follow the same nearest-tab rule.

```toml
[startup]
layout = "split"
leftFolders = ["~/source", "~/Downloads"]
leftActiveTab = 1
rightFolders = ["~/Documents", "~/Desktop"]
rightActiveTab = 0
```

`leftTabs` / `rightTabs` are accepted as aliases for `leftFolders` / `rightFolders`.

Paths can be absolute paths, environment-variable paths such as `%USERPROFILE%\Downloads`, or `~`-expanded user paths.

`geometry` sets the startup window size and/or position in X11 style `[WxH][+X+Y]` (DIPs; a leading `-` on an offset anchors it to the right / bottom edge). It forces a normal (non-maximized) window. The `-g` / `--geometry` command-line option overrides it.

```toml
[startup]
geometry = "1200x800+100+50"
```

### `[git]`

Git status is disabled by default. Open a repository and choose an approval mode from the file-list context menu under **Git status**.

- **Allow Git status for this session...** — keeps approval in memory and discards it when tfx closes.
- **Remember Git status approval...** — saves approval in the current user's private `%LOCALAPPDATA%\Tfx\GitTrust` directory. Each repository gets a `<SHA256(repository-root)>.trust` file containing the approved fingerprint.
- **Revoke Git status approval** — removes the approval, including its saved record.

Choose the other approval mode for the same repository to switch modes. Legacy `[git] trustedRoots` entries are ignored.

Windows approvals bind the work tree, Git directory and configuration file identities, the SHA-256 of the configuration, and the absolute path and SHA-256 of the Git executable. tfx checks the snapshot before and after running Git and revokes approval on a detected change. Nested repositories require separate approval. Use the same path letter case as when approving.

For Windows Git status, only ordinary `.git` directories on local fixed drives and a restricted subset of basic Git configuration are supported. Linked worktrees, junctions, symlinks, UNC/network paths, includes, external filters, extensions and ambiguous configuration syntax are rejected.

On Windows, the branch label is read directly from the repository's small `.git/HEAD` file. Displaying it does not launch Git or interpret repository configuration. Per-file status is different: tfx runs the approved Git for Windows executable only after repository approval, with a restricted environment and bounded output, time, memory and child processes. This is a constrained execution model, not a separate security boundary. Git still runs with the current Windows user's permissions, so same-user changes and races remain possible.

WSL2 repositories accessed through `\\wsl.localhost\...` or `\\wsl$\...` support branch labels and per-file Git status. The same **Git status** menu offers session approval, remembered approval and revocation. Both UNC aliases identify the same repository. Linux path components are matched case-sensitively. tfx uses the distribution's default non-root user and its system Git, independently of the Windows `[git] executable` setting.

WSL branch display reads bounded ordinary HEAD metadata using a fixed helper without launching Git. Per-file status requires approval of the Linux repository identity, configuration and tool fingerprint. The helper requires system Python 3, Git, bubblewrap with file-descriptor bind mounts and user namespace disabling, and libseccomp, on a supported x86-64 or ARM64 glibc distribution. It runs Git with a read-only repository view, fixed approved configuration, isolated namespaces, restricted syscalls, and bounded runtime and output. Unsupported Git metadata, mounted filesystems outside the distribution's root filesystem, and unavailable sandbox features are rejected. No packages are installed automatically. The selected distribution and its system runtime are trusted. WSL status refreshes on navigation and window activation because recursive UNC watchers are unreliable.

The bubblewrap sandbox is created for each per-file status request. When Git and bubblewrap finish, their processes and namespaces end; the helper closes its temporary file descriptors as it exits after the final trust check. The helper has a 7-second deadline, and a Windows-side 12-second watchdog provides an outer limit. Timeout or cancellation triggers process-tree cleanup. Approval checks and branch reads do not start bubblewrap. This cleanup does not shut down the WSL distribution or its VM. WSL manages idle shutdown separately: current WSL documentation gives `instanceIdleTimeout` a 15-second default, configurable in `.wslconfig`, and other running processes can keep a distribution active. tfx does not invoke `wsl --terminate` or `wsl --shutdown`; the latter stops all running distributions and the WSL 2 VM. See [WSL advanced settings](https://learn.microsoft.com/en-us/windows/wsl/wsl-config) and [WSL basic commands](https://learn.microsoft.com/en-us/windows/wsl/basic-commands).

Standard Git for Windows installations are detected under Program Files. For PortableGit, configure the absolute path to the actual executable.

```toml
[git]
executable = "E:/tools/PortableGit/mingw64/bin/git.exe"
```

PATH is excluded from executable discovery. If the conventional PortableGit `cmd/git.exe` wrapper is configured, tfx selects `mingw64/bin/git.exe` instead. Check the executable path in the approval dialog. The installation's DLLs and accompanying files must also be trusted, so use an installation protected from modification by other users.

Saved approvals have a private user ACL. A process running as the same user can still modify approval or repository data, and races between validation and launch remain possible. The entire Git installation's DLLs are outside the fingerprint. Session-only approval avoids retaining an approval on disk. Switching to session-only is refused when an existing saved approval cannot be removed.

#### WSL Environment Verification Command

If you see the following message:
"Git status display is unavailable. Please verify the availability of the WSL repository, Git, Python 3, bubblewrap, libseccomp, and namespaces."

```sh
test -x /usr/bin/python3 && /usr/bin/python3 -I -S -c 'import ctypes; print("python OK")'
test -x /usr/bin/git && /usr/bin/git --version
test -x /usr/bin/bwrap && /usr/bin/bwrap --version
ldconfig -p | grep libseccomp
id -u
uname -m
```

### `[shortcuts]`

Shortcuts are written with Windows-native modifier names.

```toml
[shortcuts]
reload = "f5"
goBack = "alt+left"
goForward = "alt+right"
goUp = "alt+up"
openTerminal = "ctrl+shift+t"
```

Supported modifier tokens:

| Token | Meaning |
| --- | --- |
| `ctrl`, `control` | Ctrl |
| `shift` | Shift |
| `alt` | Alt |

Supported key tokens:

| Token | Meaning |
| --- | --- |
| Single letters or digits | That key |
| `.`, `,`, `/`, `-`, `=`, `[`, `]`, `backslash` | Punctuation keys |
| `up`, `down`, `left`, `right` | Arrow keys |
| `escape`, `esc` | Escape |
| `delete`, `backspace` | Delete / Backspace |
| `return`, `enter` | Enter |
| `tab` | Tab |
| `space` | Space |
| `f1` through `f24` | Function keys |

Supported action keys:

The two toolbar toggles and shortcuts are independent. Turning both off shows one pane, enabling either shows two panes, and enabling both shows four panes. When a split is disabled, the right column or bottom row is discarded, including its tabs and folders. Re-enabling that split creates a single tab in each new pane at the corresponding visible pane's current folder. In the four-pane layout, closing the last tab of any pane leaves that tab open.

| Key | Default | Action |
| --- | --- | --- |
| `reload` | `f5` | Reload the active file pane. |
| `openTerminal` | `ctrl+shift+t` | Open the configured external terminal at the active folder. |
| `togglePreview` | `ctrl+shift+p` | Show or hide the preview pane. |
| `toggleFolderTree` | `ctrl+b` | Show or hide the folder tree (left sidebar). |
| `collapseFolders` | `ctrl+shift+b` | Collapse every node in the folder tree back to the roots. |
| `toggleRendered` | `ctrl+shift+r` | Toggle rendered vs. source view (Markdown / HTML / CSV / JSON preview). Active only while that toggle is visible. |
| `loadExternalImages` | `ctrl+shift+i` | Load images (local files and external `https:`) for the current preview, once. Active only while the button is visible. |
| `toggleSplit` | `ctrl+backslash` | Toggle vertical split (left/right). |
| `toggleHorizontalSplit` | `ctrl+shift+backslash` | Toggle horizontal split (top/bottom). |
| `swapPanes` | `ctrl+shift+x` | Swap left and right panes in the active row. |
| `focusSearch` | `ctrl+f` | Focus the search field. |
| `focusFilePane` | `ctrl+1` | Move keyboard focus to the active file list (also works from inside the terminal pane). |
| `focusTerminal` | `ctrl+2` | Move keyboard focus to the built-in terminal pane; opens it first if hidden. |
| `toggleHidden` | `ctrl+shift+.` | Show or hide hidden files. |
| `goBack` | `alt+left` | Navigate back. |
| `goForward` | `alt+right` | Navigate forward. |
| `goUp` | `alt+up` | Navigate to the parent folder. |
| `openItem` | `enter` | Open the selected item. |
| `newFolder` | `ctrl+shift+n` | Create a folder and start inline name editing. |
| `newFile` | `ctrl+n` | Create a file and start inline name editing. |
| `rename` | `f2` | Rename the selected item inline. |
| `moveToTrash` | `delete` | Move selected items to the Recycle Bin. |
| `compressToZip` | `ctrl+k` | Compress selected items to a zip archive. |
| `extractZip` | `ctrl+shift+e` | Extract selected zip archives. |
| `copyItems` | `ctrl+c` | Copy selected items. |
| `cutItems` | `ctrl+x` | Cut selected items. |
| `pasteItems` | `ctrl+v` | Paste into the active folder (files, or a new file from clipboard image / CSV / URL / rich text → `.rtf` / text). |
| `pasteAsText` | `ctrl+shift+v` | Paste the clipboard text as a plain-text (.txt) file (overrides rich text). |
| `selectAll` | `ctrl+a` | Select all visible items. |
| `newTab` | `ctrl+t` | Open a new tab in the active pane. |
| `closeTab` | `ctrl+w` | Close the active tab. |
| `nextTab` | `ctrl+shift+]` | Switch to the next tab. |
| `prevTab` | `ctrl+shift+[` | Switch to the previous tab. |
| `toggleTerminal` | `ctrl+j` | Show or hide the built-in terminal pane. (Default avoids `` ctrl+` `` because the `` ` `` key is hard to reach / IME-bound on Japanese keyboards; you can set it to `` ctrl+` `` here if your layout allows.) |
| `quit` | `ctrl+q` | Quit the application (saves the session and tears down the terminal). Ignored while the terminal pane is focused so the shell keeps `Ctrl+Q`; `Alt+F4` always closes the window. |
| `editConfig` | `ctrl+,` | Open `config.toml` in an editor (Editor Settings... command → OS `.toml` association → Notepad). |
| `showProperties` | `alt+enter` | Show the Windows properties dialog for the selected item (or the current folder when nothing is selected). |
| `quickPreview` | `space` | Open eligible text files in the in-pane editor; otherwise toggle read-only quick preview. PageUp / PageDown scroll quick preview. Space, Esc, Enter, Tab or a selection change closes quick preview. Folder listings sort the first 5,000 enumerated entries by name and show up to 500. Ignored during text field input or type-ahead. |
| `undoFileOperation` | `ctrl+z` | Undo the most recent reversible file operation. |
| `redoFileOperation` | `ctrl+y` | Redo an undone file operation. |

The `` ` `` (backtick / grave) key token is accepted for `toggleTerminal`; `[` and `]` are accepted for the tab-cycle shortcuts.

If two actions resolve to the same shortcut, the later conflicting override is ignored and tfx reports a status warning.

### `[fileHistory]`

`enabled = false` stops new move/rename log entries. `maxEntries` is the positive number of most recent operations retained. A multi-item operation counts as one entry. Undo history is separate and available only during the current session, for verified same-volume moves and renames without replacements, merges or conflicts.

### `[vim]`

Enable Vim file-list bindings with `enabled = true`. Configured shortcuts, native input fields and terminal input retain priority. File-list keys include `hjkl`, `gg`, `G`, `yy`, `x`, `p`, `dd`, `r`, `o`, `u`, `Ctrl+r`, `gt`, `gT`, and `/`.

Space opens an eligible UTF-8 text file (at most 1 MiB) in the in-pane editor's Normal mode. Use `i`, `a` or `o` for Insert mode, Escape to return to Normal mode, and Escape in Normal mode to close the editor. Supported commands include `hjkl`, `w`, `b`, `gg`, `G`, `dd`, `yy`, `p`, `v`, `V`, `/`, `n`, `N`, `u`, `Ctrl+r`, `:w`, `:wq`, `:q`, and `:q!`. The editor preserves UTF-8 BOM and uniform LF/CRLF line endings, rejects conflicting external changes, and prompts before discarding unsaved edits. Normal mode uses a block-style cursor to make the current character and the location after `/` search visible. Other items use the read-only quick preview.

### `[preview]`

`quickPreviewScope` controls the Space preview and editor area: `"active"` covers the active pane, `"all"` covers all file panes, and the default `"auto"` uses the active pane for the editor and all panes for read-only previews.

The `fields` array controls the order and visibility of file information pinned below the preview. Use `fields = []` to hide the metadata. Supported values are `name`, `kind`, `size`, `dimensions`, `location`, `created`, `modified`, `access`, `owner`, `encoding`, and `newline`. The Permission and Mode columns show symbolic access and its summary separately. The preview `access` field combines them, for example `rwx Mod`. The legacy `attributes` field is accepted for compatibility and is no longer displayed. The existing column visibility and order settings carry over to the renamed columns.

The `dimensions` field shows the original image width and height at its specified position and is hidden when image dimensions are unavailable. Add `dimensions` to the `fields` array in existing configuration files if you want to retain the dimensions display.

Set `hideMetadataWhenRendered = true` to hide the file information during rendered Markdown, HTML, CSV, TSV and JSON previews, giving the content more vertical space. Status messages and warnings remain visible. The metadata returns when switching to source view or when rendering fails. The default is `false`.

If JSON formatting succeeds but syntax highlighting fails, the formatted content remains visible and the metadata stays hidden.

### `[permissions]`

`windowsAcl = true` enables ACL evaluation for the current Windows process token. Windows uses `Full` for full control, `Mod` for standard Modify rights, and `R`, `W`, `X` or combinations for other basic rights. No access is `None`; special rights without basic access are `Other`. `showDetails = false` controls optional detailed rights in the preview, such as `Delete` and `Change ACL`. Toggling details has little effect on evaluation cost because the rights come from the same access mask. With ACL evaluation disabled or unavailable (including Windows remote shares), Windows permission and mode show `—`. These summaries do not guarantee the success of later operations.

WSL displays POSIX symbolic access, including setuid, setgid and sticky bits, and the octal mode (for example `rwsr-xr-x 4755`). The Windows ACL setting has no effect on WSL. WSL mode retrieval invokes the selected trusted distribution's `/usr/bin/stat` as its default user, without shell expansion and with bounded execution time.

The file list identifies symbolic links as `S-link`, junctions separately, and hidden items using the existing hidden-item filter. The optional Dimensions column reads image dimensions in the background only when visible in a regular folder listing. It sorts by width × height after dimension reads finish, keeping the previous order while reads are pending. Unavailable values remain at the end. Recursive search results do not trigger dimension reads. Reparse points, offline files and unsupported images have no listing dimensions. While reads are pending, the list shows `…`; unavailable values show `—`. Hiding Dimensions cancels pending reads and resets an active dimension sort to name order.

In ordinary view, dimensions are loaded for realized rows as you scroll. Sorting by dimensions loads all candidates.

### `[terminal]`

Configures both the **external** terminal (toolbar button / `openTerminal` shortcut) and the appearance of the **built-in** terminal pane (`toggleTerminal`, default `Ctrl+J` / toolbar toggle).

```toml
[terminal]
app = "C:\Program Files\WezTerm\wezterm-gui.exe"
arguments = "start --cwd {path}"
```

`app` can be an executable on `PATH`, an app execution alias such as `wt.exe` or `pwsh.exe`, or an absolute path. Windows paths may be written naturally with single backslashes. `arguments` is optional. `{path}` is replaced with the active pane's current folder and is quoted safely by tfx.

When `[terminal]` is omitted, tfx opens `wt.exe` at the active pane's folder and falls back to PowerShell if Windows Terminal is unavailable. If `app` is set but `arguments` is omitted, tfx supplies folder-opening arguments for `wt.exe`, WezTerm, PowerShell, and pwsh.

Examples:

```toml
[terminal]
app = "pwsh.exe"
arguments = "-NoExit -Command Set-Location -LiteralPath {path}"
```

```toml
[terminal]
app = "code"
arguments = "-r {path}"
```

#### Built-in terminal appearance

The `app` / `arguments` keys above configure the **external** terminal. The keys below style the **built-in** terminal pane (toggled with `toggleTerminal`, default `Ctrl+J`, or the toolbar button):

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `shell` | string | (auto) | Shell command line for the built-in pane, e.g. `"pwsh.exe -NoLogo"`. When omitted, tfx uses Windows PowerShell, falling back to `%ComSpec%` / cmd. Environment variables are expanded. |
| `font` | string | (built-in) | Font family for the built-in pane. `monospace` resolves to `Cascadia Mono, Consolas, Yu Gothic UI`. |
| `fontSize` | number | (session) | Font size (`8`–`40`). `size` is an accepted alias. Takes precedence over the persisted size. |
| color keys | string `#RRGGBB` | Campbell | Palette overrides (see below). |

`shell` selects the shell for the **built-in** terminal pane only — it's independent of `app` (which launches the **external** terminal). Example: `shell = "pwsh.exe -NoLogo"` to use PowerShell 7.

The terminal supports 16-color, xterm 256-color, and 24-bit truecolor SGR sequences. If `background` is omitted, the terminal surface stays transparent so the window's `[opacity] background` translucency shows through; set `background` to force an opaque color.

When `cursor` is omitted, the theme accent color is used. Recognized color keys (all quoted `#RRGGBB`): `background`, `foreground`, `cursor`, and the 16 ANSI slots `black`, `red`, `green`, `yellow`, `blue`, `magenta`, `cyan`, `white`, `brightBlack`, `brightRed`, `brightGreen`, `brightYellow`, `brightBlue`, `brightMagenta`, `brightCyan`, `brightWhite`.

```toml
[terminal]
shell = "pwsh.exe -NoLogo"
font = "Cascadia Mono"
fontSize = 14
foreground = "#CCCCCC"
cursor = "#00FFA3"
brightBlack = "#5A5A5A"   # PSReadLine history-prediction "ghost" text
# background = "#0C0C0C"   # omit to let window translucency show through
```

If `background` is **omitted**, the terminal surface is transparent and follows the tfx window's translucency (`[opacity] background`). Set it to a `#RRGGBB` value to force an opaque background.

`brightBlack` is the color PowerShell's PSReadLine uses for its inline history prediction. The built-in default is already dimmed (`#5A5A5A`); lower it (e.g. `#3C3C3C`) to make the suggestion preview more subtle, or raise it to make it more visible.

Drop files or folders onto an empty prompt in the built-in PowerShell, cmd, or Bash/sh terminal. tfx inserts the paths using the startup shell's quoting rules. The drop leaves the input ready for you to review and submit.

For WSL, configure a direct launch with an explicit distribution, for example `shell = "wsl.exe -d Ubuntu-22.04 --cd /mnt/e/"`. The distribution account’s default shell must be Bash, sh or Zsh. An optional `-u` / `--user` is supported. tfx uses WSL’s own path conversion for absolute Windows drive paths, including custom mount locations. Files and folders under `\\wsl.localhost\Ubuntu-22.04\` or `\\wsl$\Ubuntu-22.04\` are inserted as Linux absolute paths when the distribution matches the terminal (for example, `/home/alice/file.txt`). Other UNC paths, wrapper commands, and explicit shell commands are unsupported for WSL path drops.

#### Built-in terminal operations

- **Focus** — click either the file list or the terminal to direct keyboard input there. From either Shell or Output, use `focusFilePane` (default `Ctrl+1`) to return to the file list. Arrow keys and other terminal keys are handled by the focused terminal.
- **Interrupt** — `Ctrl+C` in Shell when no text is selected, or the `^C` header button, sends an interrupt (ETX `0x03`) to the running command.
- **Copy** — `Ctrl+C` or `Ctrl+Shift+C` copies selected text from either Shell or Output to the clipboard.
- **Paste** — `Ctrl+V` or `Ctrl+Shift+V` pastes clipboard text into the shell.
- **Insert paths** — drag files / folders from a file pane onto the terminal to type their paths (see above).
- **Close** — the `×` button, `toggleTerminal` (default `Ctrl+J`), or typing `exit` closes the pane. The toggle shortcut works in both Shell and Output. Change the configured binding if the shell needs the same key. Closing the pane keeps the shell session running, and `exit` terminates it.

### `[openWith]`

Overrides the app used when opening files by extension. Keys are extensions without the leading dot.

```toml
[openWith]
md = "code"
txt = "notepad.exe"
pdf = "C:\\Program Files\\SumatraPDF\\SumatraPDF.exe"
```

Compound extension keys can be quoted:

```toml
[openWith]
"tar.gz" = "C:\\Tools\\ArchiveViewer\\ArchiveViewer.exe"
```

Directories, zip navigation, and archive-internal files keep their existing tfx behavior.

### `[[commands]]`

Before a user-defined command runs for the first time, review it and choose either approval for this session or approval remembered across restarts. Cancel prevents execution. The same check applies to both context-menu and keyboard shortcut execution. Approval is tied to the command definition and effective execution settings; changes require approval again. Use **User command approvals** in the settings menu to revoke individual approvals or all approvals, including those for removed commands. Session approvals held in other tfx instances are not revoked.

Remembered approvals are stored per Windows user under `%LOCALAPPDATA%\Tfx\CommandTrust`. An approved command runs with the current Windows user's permissions and approval also covers future selections and working directories. External programs and scripts, and the executable selected through `PATH`, can change after approval; approve only commands and referenced files you trust. This approval is separate from Git status approval.

If a saved approval cannot be removed, execution is blocked in the current instance, but the record may remain after restart. If another instance revokes and then reapproves the same command, a pending execution that did not check between those operations may not detect the revocation.

User-defined commands shown in the file-pane context menu. Each entry runs an external program (fire-and-forget — tfx does not capture output or wait), which makes any installed interpreter (PowerShell, cmd, Git Bash, Python, …) usable without an embedded scripting runtime. A command appears in the menu only when the current selection matches all of its filters.

```toml
[[commands]]
name = "Open in Notepad"
run = "notepad.exe {path}"

[[commands]]
name = "Optimize PNG"
run = "pwsh -File C:\\scripts\\optipng.ps1 {paths}"
extensions = ["png"]

[[commands]]
name = "Open Git Bash here"
run = "C:\\Program Files\\Git\\bin\\bash.exe --login -i"
target = "folder"
selection = "single"

[[commands]]
name = "Count lines / words / chars"
run = "pwsh -NoProfile -File \"{scripts}\\wc.ps1\" {paths}"
target = "file"
terminal = true   # show the output in the built-in terminal pane

[[commands]]
name = "git push"
run = "git -C {cwd} push"
target = "current"   # acts on the current folder; shows with nothing selected
requireGit = true    # only inside a Git working copy
terminal = true      # show push output in the Output tab
shortcut = "ctrl+shift+p"   # run with a keypress
```

A command launched as a separate process (the default, `terminal = false`) does **not** show its standard output anywhere — tfx neither captures it nor keeps the window open. To see output, set `terminal = true`: the command's stdout / stderr are captured and shown in the terminal pane's **Output** tab (a read-only sink, separate from the interactive **Shell** tab). The tab strip appears once the Output tab has content. Alternatively, make the launched program keep its own window open (e.g. `pwsh -NoExit ...`).

#### Multi-line scripts

`run` can hold a whole script using TOML's multi-line literal string (`'''…'''`). The body is taken verbatim (no escaping), tokens are still substituted, and tfx runs it with the command's own `shell` if set, otherwise the **`[terminal] shell`** (falling back to PowerShell when neither is set). The script is written to a temp file and invoked in the form that shell expects: PowerShell → `.ps1` with `-NoProfile -ExecutionPolicy Bypass -File`, `cmd` → `.bat` with `/c`, `bash` / `sh` → `.sh`. Combine with `terminal = true` to see the output:

```toml
[[commands]]
name = "Image info"
extensions = ["png", "jpg", "jpeg", "gif"]
terminal = true
run = '''
$f = {path}
$img = [System.Drawing.Image]::FromFile($f)
Write-Output ("{0}  {1} x {2}  {3:N0} bytes" -f (Split-Path $f -Leaf), $img.Width, $img.Height, (Get-Item $f).Length)
$img.Dispose()
'''

# Run a script with a specific shell (cmd here) regardless of [terminal] shell:
[[commands]]
name = "Dir listing"
target = "current"
terminal = true
shell = "cmd"
run = '''
@echo off
dir /b {cwd}
'''
```

Use path tokens (`{path}`, `{paths}`, `{stem}`, …) as complete, unquoted arguments or expressions. tfx formats each value as a literal for PowerShell, cmd, or Bash/sh. For example, `$f = {path}` becomes `$f = 'C:\pics\a.png'` in PowerShell. Use ordinary script syntax for these tokens. Quoted tokens and special quoting constructs such as here-strings are rejected. cmd also rejects paths containing shell metacharacters it can expand.

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `name` | string | (required) | Label shown in the context menu. |
| `run` | string | (required) | Command line to launch. Environment variables are expanded. Supports the tokens below. |
| `extensions` | string array | all | Matching extensions without the leading dot. Omitted or `["*"]` matches every file. |
| `target` | string | `any` | `file`, `folder`, `current`, or `any`. `file` / `folder` match the selected items; `current` ignores the selection and acts on the **current folder** (the command shows even with nothing selected — right-click the empty area), useful for folder-wide actions like `git push`. |
| `selection` | string | `any` | `single`, `multiple`, or `any` — restrict by how many items are selected. (Ignored when `target = "current"`.) |
| `requireGit` | bool | `false` | When `true`, the command appears only when the current folder is inside a Git working copy. |
| `terminal` | bool | `false` | When `true`, the command's stdout / stderr stream into the terminal pane's read-only **Output** tab instead of launching a separate process. The pane opens and switches to the Output tab automatically. |
| `shortcut` | string | (none) | Keyboard shortcut, same grammar as `[shortcuts]` (e.g. `"ctrl+shift+g"`). Pressing it runs the command when the current context matches its filters. Shown in the context menu next to the command name. Command shortcuts take precedence over built-in ones. |
| `shell` | string | (none) | Shell used to run a multi-line `run` script for this command (e.g. `"cmd"`, `"pwsh.exe -NoLogo"`, `"bash"`). Overrides `[terminal] shell` for this command only. Ignored for single-line commands (which name their own executable). |

In a single-line command, use path tokens as complete, unquoted arguments to a directly launched executable. PowerShell `-File` can pass them to a fixed script path. Use the multi-line form for inline shell code or configure the actual executable if a launcher only provides a batch wrapper.

Tokens substituted in `run`:

- `{path}` — the first selected item's full path (or the current folder when nothing is selected).
- `{paths}` — every selected item, space-separated (or the current folder when nothing is selected).
- `{dir}` — the folder the item sits in (parent of the first item; the current folder when nothing is selected).
- `{name}` — the first item's file name **with** extension, e.g. `report.pdf`.
- `{stem}` — the file name **without** extension, e.g. `report`.
- `{ext}` — the extension only, without the dot, e.g. `pdf` (empty for folders).
- `{cwd}` — the current folder, regardless of selection.
- `{scripts}` — the `scripts` folder next to `config.toml` (beside `Tfx.exe`), created on demand. Use it to ship scripts alongside the config without hard-coding an absolute path — e.g. `run = "pwsh -File \"{scripts}\\wc.ps1\" {paths}"`. (Unlike the path tokens, `{scripts}` is substituted raw, so quote it yourself when the path may contain spaces.)

All filters must match for the command to appear: e.g. `extensions = ["png", "jpg"]` with `selection = "single"` shows the command only when exactly one `.png` or `.jpg` file is selected. An entry missing `name` or `run` is reported as a config warning and skipped.

## Examples

Use a larger file-list font:

```toml
version = 1

[font]
ui = "system"
mono = "Cascadia Mono"
size = 14
```

Use Explorer-like navigation shortcuts with a custom terminal:

```toml
version = 1

[shortcuts]
reload = "f5"
goBack = "alt+left"
goForward = "alt+right"
goUp = "alt+up"
openTerminal = "ctrl+shift+t"

[terminal]
app = "wt.exe"
arguments = "-d {path}"
```

Change the most visible colors:

```toml
version = 1

[colors]
fileListBackground = "#020A12"
fileForeground = "#D6F7FF"
directoryForeground = "#66D9FF"
secondaryForeground = "#4A91A8"
titleBarBackgroundActive = "#06354A"
titleBarBackgroundInactive = "#03131D"
paneBorderKeyboardTarget = "#8AEFFF"
paneBorderInactive = "#1D5265"
```

### Color Samples

The following samples use only color keys that currently affect the Windows WPF theme. Copy one block into `config.toml`, then adjust individual tokens.

#### Evergreen Terminal

A high-contrast black and green look for terminal-style browsing.

```toml
version = 1

[colors]
fileListBackground = "#020603"
headerBackground = "#050A06"
fileListRowSelected = "#12351E"
fileForeground = "#D8FFE0"
directoryForeground = "#67E887"
secondaryForeground = "#78A883"
headerForeground = "#9DF2AA"
titleBarBackgroundActive = "#0F3A1A"
titleBarBackgroundInactive = "#07150A"
paneBorderInactive = "#1A4A27"
paneBorderActive = "#4CAF65"
paneBorderKeyboardTarget = "#8DFF9E"
splitHandleActive = "#67E887"
```

#### Amber Desk

A warm amber console palette with strong active-pane separation.

```toml
version = 1

[colors]
fileListBackground = "#120800"
headerBackground = "#1C0D00"
fileListRowSelected = "#3A2406"
fileForeground = "#FFE7B0"
directoryForeground = "#FFB84D"
secondaryForeground = "#B87928"
headerForeground = "#FFD36A"
titleBarBackgroundActive = "#4A2A08"
titleBarBackgroundInactive = "#1C0D00"
paneBorderInactive = "#5A3510"
paneBorderActive = "#B87928"
paneBorderKeyboardTarget = "#FFD36A"
splitHandleActive = "#FFD36A"
```

#### Frost Graphite (Light Mode)

A light-mode graphite theme for bright rooms while keeping green directory accents.

```toml
version = 1

[colors]
fileListBackground = "#F7FAF5"
headerBackground = "#EAF3E7"
inputBackground = "#FFFFFF"
fileListRowAlternate = "#EEF6EB"
fileListRowHovered = "#E3F1DE"
fileListRowSelected = "#DDEFD8"
fileListRowSelectedForeground = "#102014"
fileForeground = "#18221A"
directoryForeground = "#167A3A"
secondaryForeground = "#5D6B60"
headerForeground = "#1C6B37"
titleBarBackgroundActive = "#D5EBD0"
titleBarBackgroundInactive = "#EAF3E7"
paneBorderInactive = "#C5D5C2"
paneBorderActive = "#6AA66F"
paneBorderKeyboardTarget = "#17813A"
splitHandleActive = "#17813A"
folderTreeSelectedInactive = "#E3F1DE"
disabledForeground = "#8A958C"
scrollbarThumb = "#AFC3AD"
scrollbarThumbHovered = "#91AB91"
scrollbarThumbDragging = "#739172"
```

Start in split view with a known right pane:

```toml
version = 1

[startup]
layout = "split"
rightFolder = "%USERPROFILE%\\Downloads"
```

## Error Handling

tfx treats these as configuration errors:

- Missing or invalid assignment syntax, such as `size: 13`
- Unsupported top-level `version`
- Non-string `ui`, `mono`, `terminal`, or `openWith` values
- Font `size` outside `8` through `40`
- Color values that are not quoted `#RRGGBB` strings
- Opacity values outside `0` through `1`
- Unknown shortcut modifiers or keys
- Shortcut conflicts

When an error is found, tfx keeps running and falls back to built-in defaults for the affected setting.
