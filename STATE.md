# Goal and environment

Start stage 6 of Arkvello for Windows in `C:\Arkvello`. The app uses C# and WinUI 3 with the pinned 7-Zip C++ services.

# Done and verified

Main filesystem and archive workflows are in the development build. Stage 5 passed 329 local checks on Windows 11. The latest portable build survived the local artifact cleanup and its manifest was verified.

The first stage 6 change adds Windows Shell properties and a WinUI archive properties dialog. The current portable x64 build compiled without warnings. Windows 11 passed 161 bridge, 47 filesystem, 93 client command and 34 navigation checks, including real ZIP member and empty-archive properties.

The desktop check confirmed Alt+Enter on one and two files on disk and on one and two members inside a 7z archive. The selected member's CRC, compression method and sizes matched the pinned 7-Zip CLI. The test window was closed without changing file properties.

The filesystem checksum command uses the 7-Zip hash service. All ten algorithms matched the CLI for a Unicode filename and for recursive data and name aggregates. A sharing violation and cancellation produced no partial digest. The Windows 11 desktop check verified SHA-256 through the context menu and read back the complete report from the clipboard. The portable build compiled without warnings.

Both benchmark modes use the upstream core and passed on Windows 11. The WinUI checks verified stopping and restarting, normal and total output, and resizing. The Release portable build compiled without warnings.

Favorites saves ten disk or archive locations, including nested archive folders. Settings applies theme, scaling, file icons, grid lines, auto-refresh and extraction memory. On Windows 11, 162 client checks passed, including profile restoration, invalid input and cancelled changes. A desktop check confirmed Alt+Shift+7 and Alt+7 in an isolated profile.

Work-folder policy and external viewer, editor and Diff are integrated. The Release build passed 31 preference checks and 110 WinUI command checks on Windows 11, including the custom scratch path, launch arguments and viewer cleanup. Split and Combine passed the UI round trip and 70 filesystem checks, including byte identity, missing parts, conflicts and cancellation. In 169 native checks, archive-member hashing matched all ten source-tree digests and retried passwords on encrypted ZIP and 7z. The latest WinUI suite matched the same SHA-256 inside and outside ZIP. Eight disposable fixture directories were cleaned with reports retained.

Commit `0fd008a` is on the Windows working branch. The current portable x64 build compiled without warnings. Windows 11 passed 169 native, 84 filesystem and 113 client command checks. Earlier checks of the same settings and navigation paths passed 31 preference and 34 navigation cases. NTFS fixtures covered hard links, file and directory symlinks, junctions, WSL reparse-point creation, and named-stream listing, creation, rename, export and deletion. The WinUI checks verified hard-link creation and the renamed stream's bytes.

# Rejected approaches

The Win32 restyle exposed legacy layout and input constraints. The agreed client uses WinUI with the existing native services. Windows 10 VM validation is deferred until the final build.

# Next step

Build and verify a browser for Arkvello's temporary files and retained recovery copies.
