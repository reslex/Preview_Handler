# Video Hover Preview (Explorer Preview Pane handler)

A Windows **Preview Handler** for File Explorer. When the Preview Pane (Alt+P) is open,
selecting a file shows a preview built by this handler, with a details block underneath
that mirrors what Windows' own Details pane shows for that file type.

What it does:

- **Tags for every file** - a tag strip sits above the preview. Assign tags from your own
  grouped catalog, click a chip to remove it, and use **Edit tags** to add groups and tags.
  Everything is stored in one JSON file; there is no database, no service and no AI.
- **Video and audio** - plays muted through LibVLC, so almost any container or codec
  works without extra installs. Videos are **skimmed** like a YouTube hover preview: every
  3 seconds the preview cuts to a point one minute further into the file, and the last cut
  wraps back to the start. Clips shorter than one minute are played at 2x speed instead.
- **Images, including animated GIF** - draws the picture (honoring EXIF orientation) or
  animates the GIF frame by frame, honoring each frame's own delay.
- **Text and source files** - opens them in an editable text box with **Save** (button or
  Ctrl+S). Files are read as UTF-8/UTF-16/ANSI with the original encoding and line endings
  preserved on save.
- **Folders** - selecting a folder lists what is inside it: subfolders first, then files in
  natural name order, each with its real icon or thumbnail (images, video first frames and
  icons included), its size, and a `Folder` / `N files - size` line for subfolders.
- **Archives** (ZIP, RAR, 7z, TAR, GZip, BZip2, XZ, Zstd and their variants such as
  `.jar`, `.apk`, `.cbz`, `.nupkg`) - lists the entries inside without extracting them.
  Images and `.ico`/`.cur` files inside the archive are decoded and shown, and subfolders
  are listed with their aggregated file count and size. A single wrapper folder (the common
  `MyProject/...` layout) is opened automatically and the header shows `in MyProject`.
- **Everything else** (PDF, Office, fonts, ...) - asks Explorer's own thumbnail providers
  for a large thumbnail; if the shell has no thumbnail for the file, the file's jumbo icon
  is drawn on the themed background.
- **Details for every file type** - reads `System.PropList.PreviewDetails` from the Windows
  Property System, which is the authoritative per-type list that the Explorer Details pane
  uses, and formats each value with Windows' own formatter. No hardcoded per-type field
  lists and no extra rows.

## How it works

| File | Responsibility |
|------|----------------|
| `VideoPreviewHandler.cs` | The COM class Explorer instantiates. Registers the wildcard association, the `Directory` association for folders, the archive extension list, plus the explicit media/image/text list, and disables low-integrity host isolation (see below). Implements `IInitializeWithItem` because Explorer initializes folder previews with a Shell item rather than a file path. |
| `VideoPreviewHandlerControl.cs` | The pane itself: classifies the selection, chooses a renderer, lays out the preview body and the details block, and runs all file I/O and thumbnail work off the UI thread (three thumbnails at a time). |
| `ContentListing.cs` | Folder and archive enumeration. Folders use `DirectoryInfo`; archives use SharpCompress (read-only, no extraction). Archive keys are normalized, a single wrapper root is flattened, folder sizes and counts are aggregated, and entries are capped at 20,000. |
| `ContentsView.cs` | Virtualized, owner-drawn icon grid for folder/archive contents. Paints only visible tiles, requests thumbnails lazily, and shows a fixed header (`N items - N folders - in <root>`). |
| `MediaTypes.cs` | Single extension table shared by preview routing, the contents grid, and archive registration. |
| `ShellDetailsReader.cs` | In-process Property System reader. Reads `System.PropList.PreviewDetails`, derives Explorer-style labels from the canonical property names, formats values with `PSFormatForDisplay`, and strips the bidi control characters some locales inject. |
| `DetailsView.cs` | Owner-drawn, scrollable details block (title, type, label/value rows) that follows the Windows light/dark theme. |
| `MediaEngine.cs` | One shared LibVLC instance. Media is fed through `SharedMediaInput` (`MediaInput` callbacks over a `FILE_SHARE_DELETE` handle) instead of a path, so playback never locks the file. |
| `SharedMediaInput.cs` | Seekable `MediaInput` implementation LibVLC reads through; the file handle is ours and allows delete sharing. |
| `ImageCanvas.cs` | Fitted image painting and GIF playback. Frames are advanced by a UI timer calling `SelectActiveFrame`, because `ImageAnimator` raises frame events but leaves the image on its first frame on current Windows builds. |
| `NativeThumbnail.cs` | `IShellItemImageFactory` thumbnails (thumbnail-only, so the shell does not fabricate an icon-on-black bitmap) plus `SHGetFileInfo`/system image list icons with an alpha-preserving 32bpp conversion. System image list calls are serialized because the COM object is not safe for concurrent worker use. |
| `TextFileSupport.cs` | Size limit, binary sniffing, encoding/BOM detection, CRLF normalization, and safe save. |
| `TagStore.cs` | JSON tag catalog (groups and tags) plus per-file assignments and a per-file keyword snapshot. Atomic rewrite, case-insensitive path keys, no SQLite and no network. Picks Roaming or LocalLow as the writable storage root. |
| `TagFileWriter.cs` | Writes the assigned names into the file's own `System.Keywords` property store (`GPS_READWRITE` + `Commit`), and reports a readable reason when the format has no writable handler. |
| `TagBar.cs` | Themed strip above the preview with assigned-tag chips (alphabetical) and the Edit link. |
| `InlineTagsView.cs` | Checkable tag rail beside the preview. Only shown when the pane is at least 620x340, so narrow panes keep the whole area for the media. |
| `TagEditorForm.cs` | Grouped, checkable tag picker plus add/rename/delete for groups and tags, and the database import entry point. |
| `TagDbImporter.cs` | Read-only SQLite import through the Windows-provided `winsqlite3.dll`. |
| `EmbeddedTagsReader.cs` | JPEG EXIF `XPKeywords` and JPEG/PNG XMP `dc:subject` reader used when the shell reports no tags. |
| `ThemeHelper.cs` | Reads the Windows app theme and exposes light/dark/high-contrast palettes. |

Everything expensive runs on a background thread; the pane paints immediately and fills in
as data arrives. Details come from an in-process Property System read (a few milliseconds
per file) instead of hundreds of cross-process `GetDetailsOf` calls.

## Requirements

- Windows 10/11, 64-bit
- **.NET SDK** for `dotnet build`
- **.NET Framework 4.8** target (SharpShell's COM registration model)
- **SharpCompress** NuGet package (managed only; archive reading has no native dependency)
- Administrator rights once, to register the handler

## Build

```powershell
dotnet build -c Release -p:Platform=x64
```

## Install / update (single EXE)

Build the installer:

```powershell
powershell -ExecutionPolicy Bypass -File .\Build-Installer.ps1
```

It produces `dist\VideoPreviewHandlerSetup.exe` (~61 MB, everything embedded). Double-click
it: Windows prompts for Administrator rights, then the EXE closes Explorer and the preview
host, copies the handler to `%ProgramFiles%\VideoPreviewHandler`, runs RegAsm, writes the
wildcard, `Directory` and per-extension associations (media, images, text, archives) and
the approved-handler entry, and restarts Explorer. Re-running the same EXE is the update path - no uninstall step, no PowerShell
commands, no open PowerShell windows to close first.

`Install.ps1` / `Uninstall.ps1` remain for manual registration if you prefer them.

## Try it

1. Open File Explorer, View tab -> **Preview Pane** (Alt+P).
2. Select a folder to see its contents, or a ZIP/RAR/7z archive to see what is inside it
   without extracting. Selecting any file previews the file itself.

## How files are chosen

1. A directory -> folder contents grid with subfolders and files.
2. An archive extension -> archive contents grid, without extraction.
3. Explicit extension lists (video, audio, images/GIF, text/code) -> dedicated renderer.
4. Unknown extension whose first bytes look like text -> text editor.
5. Known binary types (documents, executables, fonts, ...) -> shell thumbnail or icon.
6. Anything else -> shell thumbnail or icon.

Inside contents grids, only visible tiles request thumbnails. Folder thumbnails come from
the shell image list; archive images are decoded in memory from the entry stream, and
anything else falls back to its shell file-type icon.

The wildcard association only applies when Explorer has no more specific preview handler
for the file. Types that ship their own handler (for example PDF or Office documents) keep
using it; this handler does not hijack those.

## Text editing and saving

- The editor is read-only when the file itself is read-only, when it is larger than 2 MB,
  or when the content does not look like text.
- The status bar shows encoding, size, read-only state and unsaved changes.
- **Save** / **Ctrl+S** writes the buffer back to the same file, preserving the original
  encoding (including BOM) and line-ending style. The details block refreshes afterwards.
- If the file is locked by another process, saving reports the error in the status bar
  instead of losing the buffer.

## Tags

Tags work for any selected file (images, videos, documents, archives). A tag strip appears
above the preview:

- **Edit tags** opens the grouped picker. Check the tags that apply and press **OK**.
- Click an assigned chip to remove that tag from the file.
- When the preview pane is large enough (at least 620x340), an **Add tags** rail appears
  to the right of the preview with the same groups and checkable tags, so tags can be
  toggled without opening a dialog. Shrinking the pane hides the rail again. The rail
  writes each change immediately, exactly like the dialog.
- Tag names are sorted alphabetically (case-insensitive, following the current language)
  in the strip, the rail and the picker. Groups keep the order they were created in.
- The picker also creates, renames and deletes groups and tags. Deleting a tag removes it
  from every file; deleting a group removes the group and all of its tags.
- Tag names and groups live in `%APPDATA%\VideoPreviewHandler\tags.json`, together with a
  map of full file paths to tag IDs. The JSON file is rewritten atomically on each change.
  When that folder is not writable the catalog is kept in
  `%USERPROFILE%\AppData\LocalLow\VideoPreviewHandler\tags.json` instead, and an existing
  catalog is carried over to whichever location is in use. There is no SQLite database, no
  background service and no network access.
- **Tag changes are written into the file itself.** Every edit also replaces the file's
  `System.Keywords` property through the Windows Property System - the same value Explorer's
  Details pane shows in its "Tags" row - so the tags travel with the file. If Windows has no
  writable property handler for that format (for example `.txt`, `.mkv` or `.avi`), the pane
  says so explicitly; the assignment is still kept in `tags.json`.
- Assignments also follow the full path, so moving or renaming a tagged file breaks its link
  to the catalog. Folders are not tagged; the listing they show is a preview, not a tag
  target.
- **Tags already inside a file** appear automatically. The strip reads Windows' own
  `System.Keywords` property (the Details pane's "Tags" row) and, when the shell reports
  nothing, reads the metadata directly: EXIF `XPKeywords` in JPEGs and XMP `dc:subject` in
  JPEG/PNG. Missing names are added to an `Imported` group and assigned to that file.
  Removing such a chip in the strip is remembered, so the tag does not come back.
- **Import tags from database** in the picker loads the groups and tags of any SQLite
  database with the usual `groups(id, name, order_idx)` / `tags(group_id, name)` layout.
  It uses the `winsqlite3.dll` that ships with Windows, opens the file read-only and only
  copies names; nothing is fetched from the database later. The catalog still starts
  empty by design, and no personal catalog is bundled with the app.
- Writing tags needs a host outside the low-integrity container. The installer stores
  `DisableLowILProcessIsolation=1` under the handler's CLSID and verifies the value; it
  logs each registration step to `%TEMP%\VideoPreviewHandlerSetup.log`.
  `VideoPreviewHandlerSetup.exe --verify` re-checks the installed handler and returns
  `0` only when that value is present.

## Hosting model and security trade-off

Windows runs preview handlers in a low-integrity `prevhost.exe` surrogate by default. That
process cannot write to the user profile, so neither tag saving nor in-place text editing
would work. The installers therefore write `DisableLowILProcessIsolation` (DWORD `1`) under
the handler's CLSID, which makes the shell host it at medium integrity. RegAsm does not
write that value from the `[PreviewHandler]` attribute by itself. The uninstaller removes it.

Practical implications:

- Only preview files you trust. A maliciously crafted file is processed in the preview
  host at medium integrity; the code paths used here are the Windows Property System, shell
  thumbnail providers, GDI+, LibVLC and plain text reading.
- The handler writes only three things: the buffer you explicitly save in the text editor,
  the `tags.json` catalog when you change tags, and the file's own keyword property when
  you tag it. It never fetches content from the network and never writes preview caches.
- **Files are never locked.** Images and text are read into memory through handles opened
  with `FILE_SHARE_DELETE`; archives are read through the same kind of shared stream; and
  videos/audio are fed to LibVLC through `MediaInput` callbacks over a shared handle, so a
  file can be renamed, moved or deleted while its preview is on screen.
- `Unblock-Videos.ps1` remains the safe way to clear the Mark-of-the-Web flag on files you
  trust; the handler does not and cannot bypass Explorer's MotW preview block.

## Unblocking downloaded files

Since the October 2025 Windows security update, Explorer refuses to run any preview handler
on files marked as downloaded from the internet. Clear the mark on files you trust:

- One file: right-click -> Properties -> **Unblock**.
- A folder: run the helper (defaults to common media/image extensions):

```powershell
.\Unblock-Videos.ps1 -Path "$env:USERPROFILE\Downloads"
```

If the warning persists, restart Explorer once:

```powershell
Stop-Process -Name explorer -Force; Start-Process explorer.exe
```

The script deliberately does not disable the system-wide `URLACTION_SHELL_PREVIEW`
protection; that protection blocks a real NTLM-credential-theft attack and should stay on.

## Uninstall

Run `Uninstall.ps1` as Administrator. It removes only the associations that still point at
this handler, removes the approved-handler entry, unregisters the COM class, and restarts
Explorer. The project folder can then be deleted.
