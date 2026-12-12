# Goal and environment

Finish Arkvello for Windows in C:\Arkvello on codex/winui-working-slice. C# / WinUI 3 / .NET 10 x64 and 7-Zip 26.06 native services.

# Done and verified

- Baseline 2ae6ac5 passed CI. Windows 11 verified archive and file operations, utilities and settings. Shell drop to another pane passed. Physical Explorer drag awaits verification.
- Added link retargeting, single-click opening, configurable command/status bars, accessibility labels and F1 help. Local Windows 11 passed 188 bridge and 86 filesystem checks, including retargeting and stale-link rejection.
- Release build passed 125 WinUI command, 32 preference and 34 navigation checks on Windows 11.
- Reclaimed 552 MiB of intermediate builds and test data. All 554 portable payload hashes matched.
- Reviewed stages 6–8. No Windows 10 VM found in the usual local VM inventories.

# Rejected approaches

Win32 restyling exposed layout and pointer problems. Keep the independent WinUI client. Do not change host associations or publish a release during validation.

# Next step

Package and test the Explorer operations and installer.
