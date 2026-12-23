# Duplicate Organizer

> **Duplicate Organizer is not open source. All rights reserved.** You need the owner's written permission before you use, share or sell it. To ask, [open an issue](https://github.com/unknownleaves/duplicate-organizer/issues). See [LICENSE](LICENSE).

A Windows app that finds duplicate files, and the same video under different titles, then sorts the extra copies into folders.

![Two copies of a video side by side](https://raw.githubusercontent.com/unknownleaves/duplicate-organizer/screens/03-results.png)

- **Identical files** of any type, whatever they are called.
- **The same video under a different title**, even in another format, size or quality, or with black bars added. It compares pictures from each video.
- **Keeps the best version.** If it finds 480p, 1080p and 4K copies, the 4K one stays where it is and the others move. You can pick a different one.
- **Nothing is deleted unless you say so.** Extra copies move into a `_Duplicates` folder, and History can undo any run.
- **Force delete** when you are ready. Tick files in the duplicates folder and remove them for good, even if they are read-only or open in another program. The app shows whether the best copy is still safe first.
- **Light on your PC.** Quick checks rule most files out early, the work runs at low priority, and files already checked are remembered.

## Install

Paste this into PowerShell and press Enter:

```powershell
irm https://raw.githubusercontent.com/unknownleaves/duplicate-organizer/main/install.ps1 | iex
```

It adds a desktop shortcut, and gets FFmpeg once (100-200 MB). After that, the app updates itself when you say so. It needs 64-bit Windows 10 or 11.

## Privacy

Your files never leave your PC. The app only contacts GitHub, to check for and download new versions. You can turn the automatic check off in Settings.

## Limits

- Matching videos must be nearly the same length: within 2%, with at least 2 seconds and at most 30 seconds of difference.
- A copy with a long intro removed may be missed.
- Online-only cloud files are skipped, so they are not downloaded just to be compared.

## For development

| Path | What it is |
|---|---|
| `src/Engine.cs` | Finds the matches |
| `src/History.cs` | Moves files and undoes it |
| `src/Crystal.cs`, `src/Tunnel.cs` | The 3D crystal and the tunnel of video frames |
| `src/Force.cs` | Deletes ticked extras for good |
| `src/Updater.cs` | Checks for, verifies, installs and rolls back updates |
| `tests/` | Tests for matching, moving, undo and updating |

Every change is built, tested and photographed on Windows by GitHub Actions. To release, change `Version` in `src/DuplicateOrganizer.csproj` and `NOTES.md`, then press **Run workflow** on the *Build, test and release* page under Actions.

The fonts, Tomorrow and IBM Plex Sans, are under the SIL Open Font License (`src/fonts`).

## Licence

Copyright © 2026 unknownleaves. All rights reserved. Duplicate Organizer is proprietary software. Using, copying, changing, sharing or selling it needs the owner's written permission, and unauthorised use may lead to legal action: see [LICENSE](LICENSE). Third-party components keep their own licences.
