#requires -Version 7
param([switch]$Installed, [string]$Dll)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '../build' -Resolve
$check = Join-Path $build 'shell/ShellChecks.exe'
$mode = if ($Installed) { 'installed' } elseif ($Dll) { $Dll } else { Join-Path $build 'portable-x64/Arkvello.Shell.dll' }
$fixture = New-Item -ItemType Directory -Path (Join-Path $build ('shell-checks-' + [guid]::NewGuid().ToString('N')))
$parent = New-Item -ItemType Directory -Path (Join-Path $fixture.FullName 'Папка Ω & 100%')
$files = @('Один [1].txt','Two (2) & %PATH%.txt') | ForEach-Object {
    $item = Join-Path $parent.FullName $_
    [IO.File]::WriteAllText($item, "Arkvello: $_")
    $item
}
function Wait-ShellOutput([string]$Path) {
    for ($i = 0; $i -lt 300; ++$i) {
        if (Test-Path -LiteralPath $Path -PathType Leaf) { return }
        Start-Sleep -Milliseconds 100
    }
    throw "No output from Explorer action: $Path"
}
& $check $mode 'Сжать в ZIP' @files
if ($LASTEXITCODE) { throw 'The Shell menu did not start compression.' }
$archive = Join-Path $parent.FullName ($parent.Name + '.zip')
Wait-ShellOutput $archive
& $check $mode 'Извлечь в отдельные папки' $archive
if ($LASTEXITCODE) { throw 'The Shell menu did not start extraction.' }
foreach ($source in $files) {
    $result = Join-Path $parent.FullName $parent.Name (Split-Path $source -Leaf)
    Wait-ShellOutput $result
    if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $result).Hash) {
        throw "Shell round trip mismatch: $source"
    }
}
Write-Output "PASS Explorer menu, selection, native activation, ZIP and extraction ($mode)"
Write-Output $fixture.FullName
