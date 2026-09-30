# Video Hover Preview (Explorer Preview Pane handler)

Registers a real Windows **Preview Handler** for video, GIF, and image files. Explorer
calls it directly whenever a matching file is selected (one click, or arrow-key
navigation) while the **Preview Pane** (Alt+P) is open. It then:

- **Plays video/GIF** muted and looping (or "skimmed" through segments for longer videos
  - see below), using LibVLC.
- **Shows images** as a static picture.
- **Shows file details** underneath the media (mirroring what Explorer's own Details pane
  shows: size, dimensions, duration, frame rate, etc. - whatever's relevant to that file),
  plus a **Properties...** button that opens the real Windows Properties dialog.

Playback uses **LibVLC** (the VLC engine, via the LibVLCSharp NuGet package) rather than
the old Windows Media Player ActiveX control - a plain NuGet package, so `dotnet build`
alone is enough, no Visual Studio required, and it plays far more formats out of the box.

## How it works

- `VideoPreviewHandler.cs` - the COM class Explorer instantiates, registered against a
  broad list of video containers, `.gif`, and common image formats. SharpShell handles the
  low-level COM / `IPreviewHandler` / `IInitializeWithFile` plumbing.
- `VideoPreviewHandlerControl.cs` - the actual UI: media on top (LibVLC `VideoView` or a
  `PictureBox`), file name below it, then a "Details" section of label/value rows -
  styled to match Explorer's own Details pane rather than standing out as a plain white
  box.
- `ShellDetailsReader.cs` - pulls the same per-file detail fields Explorer's Details pane
  shows, via the `Shell.Application` COM object's `Folder.GetDetailsOf`, so video files
  get Duration/Frame rate/Dimensions, photos get camera info, etc. automatically - no
  hardcoded per-type field list needed.
- `ThemeHelper.cs` - reads the current Windows light/dark app theme from the registry so
  the panel's colors match Explorer instead of clashing with it.
- `Unblock-Videos.ps1` - a helper for the "could harm your computer" warning (see below).

There is no "Properties" button - by request, this build keeps the panel to media +
details only.

⚠️ **Note on the image extensions:** registering `.jpg`/`.png`/etc. here means this
handler **replaces** Windows' built-in Photo preview handler for those types. You trade
its richer viewer (EXIF-based rotation, HEIC support, zoom/pan) for this unified
media+details panel. If you'd rather keep native photo preview and only want this for
video/GIF, remove the image extensions from the `[COMServerAssociation(...)]` list in
`VideoPreviewHandler.cs`.

## Requirements

- Windows 10/11, 64-bit
- **.NET SDK** (for `dotnet build`)
- **.NET Framework 4.8 Developer Pack** (the *target*, since SharpShell's COM
  registration model relies on classic .NET Framework)
- Administrator rights (only needed once, to register the handler)

## Build

```powershell
dotnet build -c Release -p:Platform=x64
```

## Install / update

Open an elevated PowerShell (Run as Administrator), `cd` into the project folder, then:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
.\Install.ps1
```

You do **not** need to run `Uninstall.ps1` first when updating - rebuilding and
re-running `Install.ps1` re-registers the same GUID in place. If the build step
complains the DLL is in use, close any Explorer windows currently showing a preview first.

## Try it

1. Open File Explorer, View tab → **Preview Pane** (Alt+P).
2. Click any registered video/GIF/image file.

## Skimming behaviour (segments) - video only

| Duration        | Behaviour                                   |
|-----------------|----------------------------------------------|
| ≤ 30s           | Plays the whole thing at **2x** speed         |
| 30s – 1min      | Plays the whole thing at **1.5x** speed       |
| 1 – 5 min       | Jumps through **5** evenly-spaced segments    |
| 5 – 20 min      | Jumps through **15** segments                 |
| 20 – 40 min     | Jumps through **22** segments                 |
| 40 min – 1 hour | Jumps through **28** segments                 |
| > 1 hour        | Capped at **30** segments                     |

Each segment is shown for `SegmentDisplayMs` (1000ms, a constant at the top of
`VideoPreviewHandlerControl.cs`) before jumping to the next, skipping the first/last ~3%
of the video (studio logos/credits). Implemented by seeking (`MediaPlayer.Time = ...`)
rather than extracting clips, so no ffmpeg dependency. GIFs are exempt from this - they
just loop naturally at normal speed, since they're already a short authored clip.

## Avoiding "this file is in use" while previewing

Video is opened through our own `FileStream` with `FileShare.ReadWrite | FileShare.Delete`
(in `ShowVideo`), instead of just handing LibVLC a bare path. This tells Windows up front
that other programs - including Explorer itself - are allowed to rename, move, edit, or
delete the file while it's playing in the preview pane, so you're not blocked from acting
on a file just because you clicked it. This is one more thing I couldn't run-test: the
`Media(LibVLC, Stream)` constructor is a real, documented LibVLCSharp overload, but if it
turns out to behave differently than expected for some file, the code falls back to the
old bare-path approach automatically and logs nothing broken - worst case you're back to
today's locking behavior for that one file, not a crash.

## Fixing playback problems - two different situations

**If the message is exactly** "The file you are attempting to preview could harm your
computer..." - this is **not something a preview handler can fix in code.** Since the
October 2025 Windows security update, Explorer blocks *any* preview handler - built-in or
custom - from ever running on a file flagged as downloaded from the internet ("Mark of
the Web" / MotW), to prevent a credential-leak attack. The block happens before your
handler is even instantiated - no code change in this project can intercept or bypass it.
The real fix is removing that flag from files you trust (see below).

**If it's a different failure** (video area just stays black, or shows "Playback failed -
this format/codec may not be supported") - that IS something this project can and should
handle better, since it means LibVLC itself couldn't decode the file. The control now
shows that message explicitly via `MediaPlayer.EncounteredError` instead of leaving a
blank pane, so you can tell the two situations apart at a glance. If you hit this for a
specific file/format, send the exact file type and I'll look at what's needed (often a
LibVLC startup option, or in rare cases a codec that truly isn't bundled).

### Removing the MotW block

- **One file:** right-click it → Properties → check **Unblock** at the bottom.
- **A whole folder:** run the included script -
  ```powershell
  .\Unblock-Videos.ps1 -Path "D:\Movies"
  ```
- If the warning still appears immediately after unblocking, restart Explorer once
  (`Stop-Process -Name explorer -Force; Start-Process explorer.exe`) - Windows has a known
  bug where it caches the "internet zone" flag for the session.

There is a registry-level way to disable this protection entirely for the Internet Zone
(the `URLACTION_SHELL_PREVIEW` value under `Internet Settings\Zones\3`), but I'm
deliberately not including it as a script here: it's a blanket rollback of a real security
fix (it protects against NTLM-hash theft via crafted file previews), and it isn't specific
to your video files - it reopens the hole for every file type on your machine. Unblocking
the specific files you trust is the safer equivalent of what you're actually asking for.

## Wildcard / "everything else" preview

Not possible: Windows' preview-handler registration is strictly per-extension
(`HKEY_CLASSES_ROOT\.ext\shellex\{...}`) with no "match all files" fallback. The good
news is you don't need it - Explorer's built-in **Details pane** already shows an icon
plus full metadata for literally any file type, with zero extra code. Use Preview Pane for
video/GIF/images (this handler) and Details pane for everything else.

## Honest caveats - things most likely to need a fix on your machine

I wrote and revised this without a Windows box to compile and run it on:

1. **SharpShell's exact API surface** (`SharpPreviewHandler`, `PreviewHandlerControl`,
   `[COMServerAssociation]`, `[PreviewHandler]`) was verified directly against the
   SharpShell source (dwmkerr/sharpshell) rather than guessed, but exact behavior can
   still surprise on first run - check https://github.com/dwmkerr/sharpshell if needed.
2. **The segment-jumping logic** (`LengthChanged`, `MediaPlayer.Time` seeking, `SetRate`)
   is written against LibVLCSharp's documented API but not run-tested. If segments look
   misaligned or never start, check what `e.Length` actually reports in `OnLengthChanged`.
3. **`Folder.GetDetailsOf` performance** - it's called up to 300 times per file selection
   (on a background thread, so it shouldn't freeze the UI, but a very slow network drive
   could make the details panel take a moment to populate).
4. **A fresh GUID** - the placeholder `[Guid(...)]` should be replaced with your own.
5. **Explorer's "Preview Pane" only, not raw hover** - this triggers on selection, not
   pure mouse hover without clicking.

## Uninstall / cleanup

Run `Uninstall.ps1` as Administrator, then delete the project folder. Nothing else is
written to disk - the handler streams straight from the file each time it's selected.
