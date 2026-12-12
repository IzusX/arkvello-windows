#requires -Version 5.1
# Run with a trusted Arkvello portable ZIP and its SHA256SUMS on Windows x64.
[CmdletBinding()]
param([string]$PackageDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw 'Run 64-bit Windows PowerShell.' }
$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
Write-Output "Windows $($os.DisplayVersion) build $($os.CurrentBuildNumber).$($os.UBR), PowerShell $($PSVersionTable.PSVersion)"
$folder = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
$lines = @(Get-Content -LiteralPath (Join-Path $folder 'SHA256SUMS') | Where-Object { $_ -like '*-portable.zip' })
if ($lines.Count -ne 1 -or $lines[0] -notmatch '^([a-f0-9]{64})  (Arkvello-\d+\.\d+\.\d+-x64-portable\.zip)$') {
    throw 'Expected one portable archive in SHA256SUMS.'
}
$expected = $Matches[1]
$zip = Join-Path $folder $Matches[2]
if ((Get-FileHash -LiteralPath $zip).Hash -ne $expected) { throw 'Portable ZIP checksum mismatch.' }
Write-Output "PASS ZIP SHA256 $expected"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$name = 'Arkvello-smoke-' + [guid]::NewGuid().ToString('N')
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath
$root = (New-Item -ItemType Directory -Path (Join-Path $temp $name)).FullName
$exe = Join-Path $root 'Arkvello.exe'
function Invoke-ArchiveAction([string]$Verb, [string]$File) {
    $proc = Start-Process -FilePath $exe -WorkingDirectory $root -ArgumentList "--shell $Verb ""$File""" -PassThru -WindowStyle Hidden
    if (!$proc.WaitForExit(90000)) { throw "Timeout in $Verb. Close the test window. Fixture retained at $root" }
    if ($proc.ExitCode -ne 0) { throw "Action $Verb failed with exit code $($proc.ExitCode)" }
}
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $root)
    $entries = Get-Content -LiteralPath (Join-Path $root 'payload-manifest.json') -Encoding UTF8 -Raw | ConvertFrom-Json
    if (!$entries.Count -or (Get-ChildItem -LiteralPath $root -Recurse -Force -File).Count -ne $entries.Count + 1) {
        throw 'Unexpected portable file count.'
    }
    foreach ($entry in $entries) {
        $file = [IO.Path]::GetFullPath((Join-Path $root $entry.path))
        if (!$file.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) -or
            (Get-FileHash -LiteralPath $file).Hash -ne $entry.sha256) { throw "Invalid file $file" }
    }
    Write-Output "PASS $($entries.Count) payload checksums"
    $stem = 'sample ' + [char]0x0416 + ' [1] & 100%'
    $source = Join-Path $root ($stem + '.txt')
    [IO.File]::WriteAllText($source, $stem)
    $hash = (Get-FileHash -LiteralPath $source).Hash
    foreach ($format in '7z','zip') {
        $work = (New-Item -ItemType Directory -Path (Join-Path $root $format)).FullName
        $inputFile = Join-Path $work ($stem + '.txt')
        Copy-Item -LiteralPath $source -Destination $inputFile
        Invoke-ArchiveAction $format $inputFile
        Invoke-ArchiveAction 'to' (Join-Path $work ($stem + '.' + $format))
        $output = Join-Path (Join-Path $work $stem) ($stem + '.txt')
        if ((Get-FileHash -LiteralPath $output).Hash -ne $hash) { throw "Wrong $format round trip" }
        Write-Output "PASS $format creation, extraction and Unicode file SHA256"
    }
} finally {
    $path = (Resolve-Path -LiteralPath $root).ProviderPath
    if ($path -ne (Join-Path $temp $name) -or (Get-Item -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $path -Force -Recurse | Where-Object { $_.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) }) -or
        (Get-Process -Name Arkvello -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
        Write-Warning "Skipped cleanup of $root"
    } else {
        Remove-Item -LiteralPath $path -Force -Recurse
    }
}
