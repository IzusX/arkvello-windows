# Goal and environment

Finish Arkvello for Windows in C:\Arkvello on codex/winui-working-slice. C# / WinUI 3 / .NET 10 x64 and 7-Zip 26.06 native services.

# Done and verified

- Baseline 2ae6ac5 passed CI. Windows 11 verified archive and file operations, utilities and settings. Shell drop to another pane passed. Physical Explorer drag awaits verification.
- Added link retargeting, single-click opening, configurable command/status bars, accessibility labels and F1 help. Local Windows 11 passed 188 bridge and 86 filesystem checks, including retargeting and stale-link rejection.
- Release build passed 125 WinUI command, 32 preference and 34 navigation checks on Windows 11.
- Implemented classic Explorer menu and operation-only command routing. 131 WinUI checks passed including multi-file creation, extraction, test and checksum actions. An unregistered native IContextMenu test invoked the packaged executable and round-tripped two Unicode files via ZIP. One repeated drag check dropped beside a folder instead of inside. Updated row hit testing and test coordinates. Three consecutive WinUI runs passed after the fix, and the native context-menu round trip passed again.
- Built an unsigned per-user MSI and portable ZIP with WiX 5.0.2, an original application icon, local runtimes and notices. Added a disposable installation, upgrade and removal test to Windows CI.
- Commit fabd7ca passed Windows Server 2022 CI run 48995887097, including install, upgrade, installed Shell round trip and uninstall. Both packages yielded all 566 verified files plus the manifest locally.
- Added native * and # modes, Ctrl+PgDn and Shift+Enter, plus flat archive listing. 192 native, 86 filesystem, 132 WinUI, 32 preference and 34 navigation checks passed. 100,000 archive entries in 420 ms on this PC.
- Computer Use confirmed marquee selection. Fast pointer drags released before the queued Shell loop started. Both disk and archive drags missed the target, with source and destination intact. Test window closed and helper stopped.
- Commit bf869e6 passed CI 48997224321. Local MSI/ZIP hashes also passed. Removed 23 transient test directories (2981 MiB), retaining reports.
- Disk drag succeeded with release handling. Diagnostics showed that very fast cross-pane input can arrive as press and release on different lists with no movement between them. Updated capture and event routing.
- Real Windows 11 pointer tests passed for disk moves, marquee selection, rapid ZIP drops to a folder and the opposite pane, and a two-file ZIP drag. All four copies matched source SHA-256. Test window closed and Computer Use stopped.
- Reclaimed 552 MiB of intermediate builds and test data. All 554 portable payload hashes matched.
- Reviewed stages 6–8. No Windows 10 VM found in the usual local VM inventories.

# Rejected approaches

Win32 restyling exposed layout and pointer problems. Keep the independent WinUI client. Do not change host associations or publish a release during validation.

# Next step

Recheck the rebuilt packages and desktop suites, then document release readiness.
