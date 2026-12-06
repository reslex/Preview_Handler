# Video Hover Preview 1.0.0

Windows Explorer **Preview Pane** handler. Select a file or folder with `Alt+P` open and
this handler draws the preview, with a details block underneath that mirrors Windows' own
Details pane.

## Highlights

- **Media playback** through LibVLC (muted), so almost any video/audio container plays
  without extra codecs. Videos are skimmed like a YouTube hover preview: a new cut every
  3 seconds, each one minute further into the file; clips under one minute play at 2x.
- **Images**, including animated GIF playback with each frame's own delay and EXIF
  orientation honored.
- **Text and source files** open in an editable box with Save / Ctrl+S, preserving the
  original encoding and line endings.
- **Folders** list their contents as a scrollable icon grid (subfolders first, real
  thumbnails and icons, sizes, aggregated folder counts).
- **Archives** (ZIP, RAR, 7z, TAR, GZip, BZip2, XZ, Zstd and variants) are listed without
  extracting; images inside are decoded, and a single wrapper folder is opened
  automatically.
- **Everything else** (PDF, Office, fonts, ...) gets Explorer's thumbnail, falling back to
  the file's jumbo icon.
- **Details for every file type** come from the Windows Property System's
  `System.PropList.PreviewDetails` list, formatted by Windows itself.
- **Tags** for any file: a tag strip above the preview plus a checkable tag rail beside
  it. Tags are stored in a plain JSON catalog (no database, no service, no AI) and written
  into the file's own `System.Keywords` metadata too. Tags sort alphabetically; groups
  keep their own order. A separate database import lets you bring in tags from a SQLite
  catalog you already have.

## Fixes in this build

- Folder/archive contents: file names now scroll together with their tiles instead of
  disappearing when you scroll down.
- The preview host now runs outside Windows' low-integrity container
  (`DisableLowILProcessIsolation` written to HKLM), which is required for tags to be
  written into the selected file.

## Requirements

- Windows 10 or 11, 64-bit
- Administrator rights once, to register the handler

## Install / update

Run `VideoPreviewHandlerSetup.exe`. Windows asks for Administrator rights, then the setup
closes Explorer and the preview host, installs to `%ProgramFiles%\VideoPreviewHandler`,
registers the handler, and restarts Explorer. Re-running the same EXE is the update path;
no uninstall step is needed.

`VideoPreviewHandlerSetup.exe --verify` performs a read-only check of the pieces that
decide whether tags can be written and writes the result to
`%TEMP%\VideoPreviewHandlerSetup.log`.

## Uninstall

Run `Uninstall.ps1` as Administrator. It removes only the associations that still point at
this handler, the approved-handler entry and the COM registration, then restarts Explorer.
