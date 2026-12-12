# Goal and environment

Arkvello for Windows in C:\Arkvello on codex/winui-working-slice. C# / WinUI 3 / .NET 10 x64 and pinned 7-Zip 26.06 C++ services. Target Windows 11 and preserve Windows 10 build 19041 compatibility where possible.

# Done and verified

- 0.9.0 unsigned prerelease at 06a880b. Per-user MSI, portable ZIP and SHA256SUMS in build/release. Executable under build/portable-x64. 566 files verified in each package and again after cleanup.
- Windows 11 build 26300.10251 passed 192 bridge, 86 filesystem, 132 WinUI, 32 preferences and 34 navigation checks. Real pointer drops and marquee selection passed across panes. Clipboard staging and the native menu round trip passed. Computer Use stopped.
- Windows Server 2022 CI 48999055567 passed install, upgrade, installed DLL, profile preservation and removal. Windows PowerShell 5.1 verified the portable ZIP and 7z and ZIP round trips on Windows 11. Temporary build and test data removed.
- docs/RELEASE-VALIDATION.md maps the 49 inventory groups, limitations and reproduction steps. Full parity remains open. No prepared Windows 10 guest was found locally.

# Rejected approaches

Win32 restyling caused interaction problems. Keep the separate WinUI client. Server CI cannot establish clean Windows desktop compatibility. No local registration, signing or public release during validation.

# Next step

Run the trusted ZIP with SHA256SUMS and scripts/test-portable-windows.ps1 on a clean Windows 10 22H2 x64 VM, then verify registered Explorer interactions and complete the outstanding parity matrix before stable release.
