#requires -Version 7.0
param([switch]$SkipBuild, [switch]$UpgradeFixture)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    if (!$SkipBuild) { & ./scripts/publish-winui.ps1 }
    $env:DOTNET_CLI_HOME = Join-Path $repo 'build/dotnet-home'
    $env:NUGET_PACKAGES = Join-Path $repo 'build/nuget'
    $wix = Join-Path $repo 'build/wix/wix.exe'
    if (!(Test-Path $wix)) {
        & dotnet tool install wix --version 5.0.2 --tool-path build/wix --source https://api.nuget.org/v3/index.json --allow-roll-forward
        if ($LASTEXITCODE) { throw 'WiX restore failed.' }
    }
    if ((& $wix --version) -notlike '5.0.2+*') { throw 'WiX 5.0.2 required.' }
    $out = (New-Item -ItemType Directory -Force build/release).FullName
    $work = (New-Item -ItemType Directory -Force build/installer).FullName
    $payload = (Resolve-Path 'build/portable-x64').Path
    $version = (Get-Item "$payload/Arkvello.exe").VersionInfo.FileVersionRaw.ToString(3)
    if ($UpgradeFixture) { $version = '0.0.1'; $out = $work }
    $manifest = Get-Content "$payload/payload-manifest.json" -Raw | ConvertFrom-Json
    $paths = @(foreach ($entry in $manifest) {
        $path = [IO.Path]::GetFullPath($entry.path, $payload)
        if (!$path.StartsWith($payload + '\', [StringComparison]::OrdinalIgnoreCase) -or
            (Get-FileHash -LiteralPath $path).Hash -ne $entry.sha256) { throw "Invalid payload: $path" }
        $entry.path
    })
    $paths += 'payload-manifest.json'
    if ($paths.Count -ne (Get-ChildItem -LiteralPath $payload -File -Recurse -Force).Count) { throw 'Unexpected files in payload.' }

    # Stable per-directory components with HKCU key paths for a per-user install.
    function Get-PayloadId([string]$relative) {
        $key = 'Arkvello.Windows.x64/' + $relative.ToLowerInvariant()
        return 'D' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($key))).Substring(0,32)
    }
    function Get-DirectoryId([string]$relative) {
        if (!$relative) { return 'INSTALLFOLDER' }
        Get-PayloadId $relative
    }
    $directories = @{}
    $groups = $paths | Group-Object { [IO.Path]::GetDirectoryName($_) }
    $xml = @(
        '<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs"><Fragment>'
        foreach ($group in $groups) {
            $folder = $group.Name
            while ($folder -and !$directories.ContainsKey($folder)) {
                $directories[$folder] = $true
                $parent = Get-DirectoryId ([IO.Path]::GetDirectoryName($folder))
                $leaf = [Security.SecurityElement]::Escape([IO.Path]::GetFileName($folder))
                '<DirectoryRef Id="{0}"><Directory Id="{1}" Name="{2}"/></DirectoryRef>' -f $parent,(Get-DirectoryId $folder),$leaf
                $folder = [IO.Path]::GetDirectoryName($folder)
            }
        }
        '<ComponentGroup Id="PayloadFiles">'
        foreach ($group in $groups) {
            $id = Get-PayloadId $group.Name
            $guid = [guid]::ParseExact($id.Substring(1),'N')
            '<Component Id="C{0}" Guid="{1}" Directory="{2}">' -f $id,$guid,(Get-DirectoryId $group.Name)
            '<RegistryValue Root="HKCU" Key="Software\Arkvello\Installer\Components" Name="{0}" Type="integer" Value="1" KeyPath="yes"/>' -f $id
            foreach ($relative in $group.Group) {
                '<File Id="F{0}" Source="$(Payload)\{1}"/>' -f (Get-PayloadId $relative),[Security.SecurityElement]::Escape($relative)
            }
            '</Component>'
        }
        '</ComponentGroup></Fragment></Wix>'
    )
    $xml | Set-Content -LiteralPath "$work/files.wxs" -Encoding utf8
    $msi = Join-Path $out "Arkvello-$version-x64.msi"
    & $wix build -arch x64 -d "Version=$version" -d "Payload=$payload" -intermediateFolder "$work/obj" -pdbtype none -o $msi packaging/Arkvello.wxs "$work/files.wxs"
    if ($LASTEXITCODE) { throw 'MSI build failed.' }
    if (!$UpgradeFixture) {
        $zip = Join-Path $out "Arkvello-$version-x64-portable.zip"
        $stream = [IO.File]::Create($zip)
        try { [IO.Compression.ZipFile]::CreateFromDirectory($payload, $stream) }
        finally { $stream.Dispose() }
        Get-FileHash -LiteralPath $msi,$zip | ForEach-Object {
            '{0}  {1}' -f $_.Hash.ToLowerInvariant(),[IO.Path]::GetFileName($_.Path)
        } | Set-Content "$out/SHA256SUMS" -Encoding ascii
    }
    Write-Output "Built $msi"
} finally { Pop-Location }
