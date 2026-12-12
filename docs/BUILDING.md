# Windows x64 development build

For the WinUI application, see the [build prerequisites](WINUI-SLICE.md) and
[packaging, tests and clean-machine checklist](RELEASE-VALIDATION.md).
Run `pwsh -NoProfile -File scripts/package-windows.ps1` to build the client
and both x64 packages. This restores WiX 5.0.2 under `build/wix`.
PowerShell 7 command `./scripts/publish-winui.ps1` builds the self-contained
development folder at `build/portable-x64/`; keep that entire folder together.
The script includes generated PRI/XBF resources, app-local .NET/WinAppSDK,
dependency notices and a SHA-256 payload manifest. It installs/registers nothing.
`prepare-stage3-fixtures.ps1` plus `test-stage3-client.ps1` run opt-in,
application-owned layout/lifetime checks, not injected pointer/keyboard tests.
See [current validation and its limits](STAGE3-VALIDATION.md).
For the stage 4 filesystem increment, also run
`dotnet run --project tests/Arkvello.FileChecks -- "$PWD"` and
`./scripts/test-stage4-client.ps1` after publishing. The latter opens/closes its
own diagnostic window and uses new fixture files under build/, without changing
the system clipboard. Windows.Storage needs a normal desktop token; a restricted
execution sandbox returned E_ACCESSDENIED despite ordinary file I/O succeeding.
See [stage 4 evidence](STAGE4-VALIDATION.md).

## Local build cleanup

After each completed development stage, remove obsolete publish copies and
generated test fixtures under `build/`. Keep the current `build/portable-x64/`,
the dependencies used for incremental builds and tests, and any fixtures needed
to investigate an open issue. Save validation reports and useful logs before
removing bulky test inputs and outputs. Tests can regenerate their fixtures on
the next run.

## Prerequisites

- Windows x64; Windows 11 is the intended UI target.
- Visual Studio 2022 or newer / Build Tools with **Desktop development with C++**,
  MSVC x64/x86 tools (including MASM), and a Windows SDK.
- Git and PowerShell. No .NET, Rust, WinUI or third-party package manager is needed.

The build script locates the latest installed MSVC tools using `vswhere` and
initializes `vcvars64.bat`. It uses the original release NMAKE makefiles without
overriding their optimization, runtime, assembler or warning settings.

## Build and check

This section describes the retained Win32 baseline. For the current C# / WinUI
client, .NET is also required; use the [WinUI build instructions](WINUI-SLICE.md).

From the repository root, in a normal PowerShell terminal:

```powershell
.\scripts\build-windows.cmd
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
.\scripts\test-windows.ps1
```

`scripts\build-windows.cmd core` builds only 7z.dll and 7z.exe, without the old
GUI/FM targets. `scripts\build-native-bridge.cmd` uses this mode, then compiles
the explicit list in `src/Arkvello.Native/sources.txt` directly into the service
DLL. It does not consume objects from an old FM build. Native service objects
are fully recompiled on every invocation, including after header changes.
Logs/link responses and a map are under `build/native-bridge/`.

If local PowerShell policy blocks scripts, run the test in a separate process:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-windows.ps1
```

Outputs in `build/windows-x64/`:

- `7zFM.exe`: original file manager.
- `7zG.exe`: GUI archive operations invoked by the file manager.
- `7z.dll`: full archive/codec library.
- `7z.exe`: console client used for functional smoke tests.
- Original license notices.

Keep these binaries together. Build logs are in `build/logs/`; intermediate
objects are in the four component directories under `x64/`. Repeated builds
are incremental. For a clean build, remove those four generated `x64/`
directories listed in `.gitignore`, then run the script again.

The source repository does not contain the release's translated `Lang/` files
or compiled help file. This baseline uses the built-in English interface;
translation/help packaging will be addressed separately. No installer or
Explorer registration is performed.

## Validation scope

The smoke script creates 7z, ZIP and header-encrypted 7z archives containing a
Unicode filename with a space. It tests each archive, extracts it and compares
SHA-256 with the original. Temporary results stay under `build/smoke-*` for
inspection. This checks real archive operations through the built `7z.dll`;
it does not verify GUI behavior.

For a manual baseline check, launch `build/windows-x64/7zFM.exe` and check disk
navigation, opening an archive, and Add/Extract dialogs. The current build still
shares original 7-Zip user settings; use disposable files for archive operations.

GitHub Actions (`Windows x64`) runs the same build and smoke scripts on
`windows-2022` and uploads binaries and logs. These are unsigned development
artifacts, not a product release. The runner image and installed toolset can
change: the build is repeatable from source, but byte-for-byte reproducibility
is not claimed. ARM64 and installer builds are outside this first milestone.

## Initial baseline verification (2026-11-15)

- Local: Visual Studio Build Tools 2026 18.10.2, MSVC 14.51.36231,
  Windows SDK 10.0.26100.0. All four components built successfully.
- Local smoke tests passed under Windows PowerShell 5.1.
- [Windows CI run](https://github.com/IzusX/arkvello-windows/actions/runs/43712956783):
  all four components built and all archive smoke tests passed on `windows-2022`.
- GUI interaction has not been verified: the desktop automation runtime failed
  to initialize (`failed to write kernel assets`, OS error 3). Manual window,
  navigation and dialog checks remain to be performed.

Subsequently, the user confirmed that `7zFM.exe` launches and looks identical
to the original file manager. This closes the startup/appearance baseline
check only. Navigation, dialogs and full GUI behavior remain unverified; use
the [UI regression checklist](UI-REGRESSION.md) to record further coverage.

## Native prototype checks (stage 4)

The main window, Add to Archive and nested Options now have an Arkvello
presentation adapter. Run `scripts\build-native-ui-test.cmd` followed by
`scripts\test-native-ui.ps1` for private-desktop GUI integration checks and
GUI-created 7z/ZIP round trips. GitHub Actions runs these in addition to the
CLI/DLL smoke suite and uploads native evidence separately. See
[native prototype coverage and limitations](NATIVE-PROTOTYPE.md), especially
the distinction between message-based checks and manual DPI/accessibility
validation. Original system-DPI-aware manifests are retained.
