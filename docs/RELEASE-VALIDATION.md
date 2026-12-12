# Arkvello 0.9.0 for Windows x64

2026-12-13 · Application commit `06a880b` · 7-Zip 26.06 · Russian UI · unsigned prerelease.

## Run the application

- **Portable** — extract the entire ZIP to a writable folder and start
  `Arkvello.exe`. Keep the adjacent runtimes, codecs and resources together.
  No setup or Explorer registration is required. Arkvello has its own user profile.
- **Per-user MSI** — installs under `%LOCALAPPDATA%\Programs\Arkvello`, adds
  a Start menu shortcut, registers Open With capabilities and adds the classic
  Explorer submenu. On Windows 11 look under **Показать дополнительные параметры**.
  Choose default apps separately in Windows Settings. Close Arkvello before upgrading.
- **Quick actions** — select files in one directory. Add, 7z, ZIP, extract,
  extract here, extract to separate folders, test, hashes and SHA-256 creation
  or verification run without navigating the file manager. Some actions need
  a dialog. Windows command-line length limits apply.
- **Drag** — release over the destination list or a folder row to copy members
  out of an archive. For an external target hold the button during preparation.
  Use Extract for items requiring a password or an interactive memory prompt.
  For disk files, Ctrl requests a copy and Shift requests a move.

## Evidence

Local Windows 11 x64, build 26300.10251. The five suites passed **476 checks**.

| Suite | Passed | Examples |
| --- | ---: | --- |
| Native archive bridge | 192 | Cryptography prompts, corrupt inputs, nested updates, split archives, SFX, cancellation, explicit open modes |
| Filesystem | 86 | Copy/move conflicts, deletion, named streams, five link types, changed-target rejection |
| Desktop commands | 132 | Archive operations, settings, utilities, Shell actions, selection and drag |
| Window preferences | 32 | Round trips, legacy and malformed settings |
| Navigation and layout | 34 | Light and dark views, four file layouts and large-list navigation |

The native list test opened and enumerated 100,000 archive entries in 420 ms
on this host. This single measurement excludes rendering and does not predict
performance on other archives. Desktop evidence includes eight view captures.
The offscreen renderer omits the composed Mica backdrop. Use the live window
to check its color and contrast.

Additional checks on the packaged application:

- Fast pointer gestures moved files on disk and copied ZIP members into a folder
  and the opposite pane. A marquee selected two files and dragging the group
  copied both. All four output copies matched source SHA-256. Test staging emptied.
- A native context menu harness created and extracted a ZIP containing Unicode
  names, spaces, brackets, ampersands and percent signs. Source and output matched.
- Administrative MSI extraction and portable ZIP extraction each yielded exactly
  566 matching files and the expected manifest. No installation on the developer PC.
- Windows PowerShell 5.1 verified the shipped ZIP, launched the extracted client,
  created 7z and ZIP archives and checked the extracted Unicode file bytes.
- [Windows Server 2022 verification](https://github.com/IzusX/arkvello-windows/actions/runs/48999055567)
  covers a fresh build, package checks, a per-user installation of the 0.0.1
  fixture, upgrade to 0.9.0, registration values, installed payload hashes,
  a Shell ZIP round trip, uninstall and preservation of profile data and the
  ZIP default. The fixture uses the same application payload with an older MSI
  version. The privileged CI runner loads the installed DLL directly.

## Reproduce

Use a Windows x64 build machine with the [WinUI tools](WINUI-SLICE.md).
From the repository root in PowerShell 7:

```powershell
./scripts/package-windows.ps1
./scripts/test-packages.ps1
./scripts/test-shell.ps1
./scripts/test-portable-windows.ps1 -PackageDirectory ./build/release
```

Packages and hashes are in `build/release`. The portable folder is in
`build/portable-x64`. For desktop fixtures see [the client checks](STAGE4-VALIDATION.md).
Use the following installation test only in a disposable clean VM with the
built repository, including `build/shell/ShellChecks.exe` and both packages.
Run as a standard user to exercise COM activation through the registered class.

```powershell
./scripts/package-windows.ps1 -SkipBuild -UpgradeFixture
./scripts/test-installer.ps1 -DisposableVM
```

For a clean Windows 10 22H2 or Windows 11 VM without development tools, copy
the trusted portable ZIP, `SHA256SUMS` and `scripts/test-portable-windows.ps1`
into one folder. Run `powershell.exe -NoProfile -File .\test-portable-windows.ps1`
there. Record OS build, ZIP hash and results. The script creates a disposable
folder, checks the payload and exercises the two archive formats without MSI.
This test does not verify Explorer registration.

## Coverage against the 49 inventory groups

This index ties the [source inventory](CAPABILITY-ASSESSMENT.md) to the
current build. A working route only covers the examples listed.

| Groups | Available | Still missing or awaiting acceptance |
| --- | --- | --- |
| NAV-01–06 | Drive picker, paths and history, favorites, two panes, nested and flat browsing, Open Inside | Virtual roots and network provider equivalence, exceptional archive handlers |
| VIEW-01–05 | Four layouts, timestamps, columns, masks, marks, refresh, status and toolbar | Parent row option, full-row toggle, focus checks with assistive technology |
| FILE-01–05 | External tools, staged update-back, copy, move, recycle, clipboard, internal drag | Live Explorer transfer and cancellation, cloud files and uncommon links |
| FILE-06–09 | Disk rename and creation, properties, links and NTFS stream management | Archive rename and folder creation, comments, raw metadata and full stream behavior |
| ARC-01–06 | Add, Extract, Test, update, deletion, encryption, split volumes, SFX | Uncommon metadata and codec combinations, source cleanup through links |
| OP-01–06 | Progress, cancellation, conflicts, passwords, memory and issue reporting | Background scheduling and uncommon callback sequences against upstream |
| UTIL-01–06 | Split and Combine, hashes, checksums, benchmarks, recovery copies and Diff | Conditional 7vc commands and external tool compatibility |
| SET-01–06 | Local preferences, scratch folder, external programs, MSI capabilities | More languages, individual Explorer action preferences and 32-bit integration |
| INT-01–04 | Classic menu, launch arguments, file pickers, help, About and packaging | In-app system menu, MAPI variants and live registered Explorer checks |
| NEW-01 | WinUI, Mica fallback, Fluent icons, scale, light and dark layouts | Clean Windows 10 and 11, high contrast, Narrator and mixed DPI |

## Before stable release

- Execute the [clean desktop matrix](WINDOWS-COMPATIBILITY.md) on Windows 10
  22H2 and Windows 11. No Windows 10 VM was available locally. Check standard-user
  COM activation, coexistence with original 7-Zip, real Explorer menus, Open With,
  drag to and from a separate Explorer window, Escape and interrupted transfers.
- Verify actual contrast themes, Narrator, large text, keyboard focus and moving
  between displays at different DPI. Complete localization beyond Russian.
- Close the inventory gaps above, including the large-pages setting, and run
  the remaining [regression cases](UI-REGRESSION.md) against upstream.
  Source cleanup after compression currently excludes links.
- Decide signing and publication separately. No public release or Windows 10
  compatibility certification has been issued.
