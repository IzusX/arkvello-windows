#requires -Version 7.0
# Only for a disposable Windows runner or a fresh test VM.
param([switch]$DisposableVM)
$ErrorActionPreference = 'Stop'
if (!$DisposableVM -and $env:GITHUB_ACTIONS -ne 'true') { throw 'Use a disposable VM for installation tests.' }
$repo = Split-Path -Parent $PSScriptRoot
$install = Join-Path $env:LOCALAPPDATA 'Programs\Arkvello'
$settings = Join-Path $env:LOCALAPPDATA 'Arkvello'
$classes = 'HKCU:\Software\Classes'
$shell = "$classes\CLSID\{78C8A82A-9CA7-441F-A0C1-CFDEA2F42DE6}\InprocServer32"
$menu = "$classes\AllFilesystemObjects\shellex\ContextMenuHandlers\Arkvello"
$open = "$classes\Arkvello.Archive\shell\open\command"
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Arkvello.lnk'
foreach ($path in $install,$settings,$shell,$menu,$open,$shortcut) {
    if (Test-Path -LiteralPath $path) { throw "Expected clean VM. Found $path" }
}
function Get-ZipDefault {
    (Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.zip\UserChoice' -ErrorAction SilentlyContinue).ProgId
}
$previousDefault = Get-ZipDefault
function Invoke-Installer([string]$mode,[string]$msi,[string]$step) {
    $log = "$repo\build\logs\msi-$step.log"
    $process = Start-Process msiexec.exe -Wait -PassThru -WindowStyle Hidden -ArgumentList "$mode ""$msi"" /qn /norestart /L*v ""$log"""
    if ($process.ExitCode -ne 0) {
        Select-String -LiteralPath $log -Pattern 'Return value 3' -Context 10,0
        throw "$step failed with $($process.ExitCode)"
    }
    Write-Output "PASS $step"
}
$package = @(Get-ChildItem "$repo/build/release" -Filter '*.msi')
if ($package.Count -ne 1) { throw 'Expected exactly one current MSI.' }
$fixture = "$repo\build\installer\Arkvello-0.0.1-x64.msi"
$current = $null
try {
    Invoke-Installer /i $fixture install
    $current = $fixture
    if (!(Test-Path $shortcut) -or !(Test-Path $menu)) { throw 'Missing integration after fresh install.' }
    New-Item -ItemType Directory -Path $settings -Force | Out-Null
    Set-Content "$settings/profile-test.txt" 'preserve'
    Invoke-Installer /i $package[0].FullName upgrade
    $current = $package[0].FullName
    $command = (Get-Item -LiteralPath $open).GetValue('')
    if ($command -ne ('"' + $install + '\Arkvello.exe" --open "%1"') -or
        (Get-Item -LiteralPath $shell).GetValue('') -ne "$install\Arkvello.Shell.dll" -or
        (Get-Item -LiteralPath $menu).GetValue('') -ne '{78C8A82A-9CA7-441F-A0C1-CFDEA2F42DE6}' -or
        (Get-Item -LiteralPath 'HKCU:\Software\Arkvello\Capabilities\FileAssociations').GetValue('.7z') -ne 'Arkvello.Archive' -or
        (Get-ZipDefault) -ne $previousDefault) { throw "Invalid registration: $command" }
    foreach ($entry in (Get-Content "$repo/build/portable-x64/payload-manifest.json" -Raw | ConvertFrom-Json)) {
        $path = Join-Path $install $entry.path
        if ((Get-FileHash -LiteralPath $path).Hash -ne $entry.sha256) { throw "Bad installed file: $path" }
    }
    Write-Output 'PASS installed files, registration, quoted paths and default app coexistence'
    # Elevated CI tokens can ignore HKCU COM registration. Validate those values
    # above and exercise the installed DLL directly under the hosted runner.
    if ($env:GITHUB_ACTIONS -eq 'true') { & "$PSScriptRoot/test-shell.ps1" -Dll "$install\Arkvello.Shell.dll" }
    else { & "$PSScriptRoot/test-shell.ps1" -Installed }
    Start-Sleep -Seconds 2
} finally {
    if ($current) { Invoke-Installer /x $current uninstall }
}
foreach ($path in "$install\Arkvello.exe",$shell,$menu,$open,$shortcut) {
    if (Test-Path -LiteralPath $path) { throw "Uninstall left $path" }
}
if ((Get-ZipDefault) -ne $previousDefault -or (Get-Content "$settings/profile-test.txt") -ne 'preserve') {
    throw 'Uninstall changed user data or default application.'
}
Remove-Item -LiteralPath "$settings/profile-test.txt"
if (!(Get-ChildItem -LiteralPath $settings -Force)) { Remove-Item -LiteralPath $settings }
Write-Output 'PASS unregistration and user profile preservation'
