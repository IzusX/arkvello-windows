# Goal and environment

Complete stage 6 of Arkvello for Windows in `C:\Arkvello`. The app uses C# and WinUI 3 with pinned 7-Zip C++ services on `codex/winui-working-slice`.

# Done and verified

- Main file and archive workflows passed stage 5. Stage 6 adds properties, hashes, benchmarks, favorites, preferences, external apps, work-folder policy, Split/Combine, links and NTFS streams.
- The temporary-copy browser lists tracked preview and recovery copies. Windows 11 verified cancel and confirmed deletion, with active or open copies and additional files protected.
- SHA-256 manifest generation and verification share the pinned 7-Zip Hash handler. The CLI accepted Arkvello's files. Tests covered Unicode, nested files, SHA256SUMS, mismatches and missing inputs.
- Portable x64 compiled without warnings. All 554 payload hashes matched. Windows 11 passed 181 native, 84 filesystem, 118 client command, 31 preference and 34 navigation checks. Removed eight disposable test directories and preserved the reports.
- Commit `ea57487` passed GitHub Actions run 48035577400.
- Archive clipboard staging preserves ordinary file and folder names, retains copies after navigation, and records them for explicit cleanup. Explorer's Paste verb copied the exact bytes from a closed archive through CF_HDROP. The exploratory run hit an error restoring the test clipboard after the copy; the optional test now requires an empty clipboard before publishing. The regular Windows 11 run passed 188 native, 84 filesystem, 121 client command, 31 preference and 34 navigation checks. All 554 portable payload hashes matched, and seven test fixture directories were removed with reports retained.
- Commit `e9acf9b` passed GitHub Actions run 48038336823.
- Archive drag prepares the validated clipboard-style export while the pointer is held, passes a copy-only data object to Windows Shell, and cleans staging on cancellation and after the synchronous drop. Windows 11 passed 125 WinUI command, 31 preference and 34 navigation checks, with the portable manifest intact. The native Shell target copied a Unicode file and nested folder; the physical-pointer check was interrupted by desktop focus loss. Four disposable fixture folders were removed, with test reports retained.

# Rejected approaches

The Win32 restyle exposed legacy layout and input constraints. The agreed client uses WinUI with the existing native services. Windows 10 VM validation is deferred until the final build.

# Next step

Complete the desktop Explorer gesture check. Stage 6 remains open.
