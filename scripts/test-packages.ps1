#requires -Version 7.0
# Administrative extraction only. Does not install, register or launch Arkvello.
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '../build' -Resolve
$packages = Join-Path $build 'release'
$checksums = Get-Content -LiteralPath "$packages/SHA256SUMS"
if ($checksums.Count -ne 2) { throw 'Missing package hashes' }
foreach ($line in $checksums) {
    $digest,$name = $line -split '  ',2
    if ($name -notmatch '^Arkvello-[0-9.]+-x64(\.msi|-portable\.zip)$') { throw 'Invalid package name' }
    $file = Join-Path $packages $name
    if ((Get-FileHash -LiteralPath $file).Hash -ne $digest) { throw "Wrong package hash: $name" }
    if ($name.EndsWith('.msi')) { $msi = $file } else { $zip = $file }
}
$work = New-Item -ItemType Directory -Path (Join-Path $build ('package-checks-' + [guid]::NewGuid().ToString('N')))
$root = $work.FullName
$process = Start-Process msiexec.exe -ArgumentList "/a ""$msi"" /qn /L*v ""$root\extract.log"" TARGETDIR=""$root\msi""" -WindowStyle Hidden -PassThru -Wait
if ($process.ExitCode) { throw "MSI extraction failed ($($process.ExitCode)): $root\extract.log" }
$unpacked = @(Get-ChildItem -LiteralPath "$root/msi" -Recurse -File -Filter 'Arkvello.exe')
if ($unpacked.Count -ne 1) { throw 'Expected one app in MSI.' }
[IO.Compression.ZipFile]::ExtractToDirectory($zip, "$root/zip")
$manifest = Join-Path $build 'portable-x64/payload-manifest.json'
$entries = Get-Content $manifest -Raw | ConvertFrom-Json
foreach ($folder in $unpacked[0].DirectoryName, "$root/zip") {
    if ((Get-FileHash -LiteralPath "$folder/payload-manifest.json").Hash -ne (Get-FileHash $manifest).Hash -or
        (Get-ChildItem -LiteralPath $folder -File -Recurse -Force).Count -ne ($entries.Count + 1)) {
        throw "Unexpected files in $folder"
    }
    foreach ($entry in $entries) {
        $path = Join-Path $folder $entry.path
        if ((Get-FileHash -LiteralPath $path).Hash -ne $entry.sha256) { throw "Payload mismatch: $path" }
    }
    Write-Output "PASS $($entries.Count) files and payload manifest in $folder"
}
