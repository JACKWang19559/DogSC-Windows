#Requires -Version 7.2
[CmdletBinding()]
param(
    [string]$FFmpegPath,
    [string]$FFmpegLicense,
    [switch]$NoZip
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repository = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $repository '.tools\dotnet\dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { (Get-Command dotnet.exe).Source }
if (!$FFmpegPath) { $FFmpegPath = (Get-Command ffmpeg.exe).Source }
$FFmpegPath = (Resolve-Path -LiteralPath $FFmpegPath).Path
$distribution = Split-Path -Parent (Split-Path -Parent $FFmpegPath)
if (!$FFmpegLicense) { $FFmpegLicense = Join-Path $distribution 'LICENSE' }
if (!(Test-Path -LiteralPath $FFmpegLicense -PathType Leaf)) {
    throw 'Specify the license supplied with this FFmpeg binary using -FFmpegLicense.'
}
$info = & $FFmpegPath -hide_banner -version
$encoders = & $FFmpegPath -hide_banner -encoders
$filters = & $FFmpegPath -hide_banner -filters
if (!(($encoders -match '\blibx264\b') -and ($encoders -match '\baac\b') -and ($filters -match '\bperspective\b'))) {
    throw 'This package needs FFmpeg 7+ with libx264, AAC and perspective.'
}

$dist = Join-Path $repository 'dist'
$package = Join-Path $dist 'DogSC'
$staging = Join-Path $dist ('.stage-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
$project = Join-Path $PSScriptRoot 'DogSC\DogSC.csproj'
# Incremental builds can reuse DLLs that embed an absolute local PDB path.
& $dotnet clean $project -c Release -r win-x64 --nologo -v:q
if ($LASTEXITCODE) { throw 'Release clean failed.' }
& $dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $staging
if ($LASTEXITCODE) { throw 'DogSC build failed.' }
foreach ($name in 'DogSC.exe','DogSC.dll','DogSC.pri','App.xbf','Microsoft.ui.xaml.dll','ScreenRecorderLib.dll','SkiaSharp.dll','libSkiaSharp.dll','coreclr.dll','dog.png') {
    if (!(Test-Path -LiteralPath (Join-Path $staging $name))) { throw "Publish is missing $name" }
}
Get-ChildItem -LiteralPath $staging -Filter '*.pdb' -File | Remove-Item
# The setup script checks pinned hashes before copying and only downloads missing or damaged assets.
& (Join-Path $PSScriptRoot 'setup-speech.ps1') -CopyTo (Join-Path $staging 'speech')
$mcp = Join-Path $staging 'mcp'
& $dotnet clean (Join-Path $PSScriptRoot 'Mcp\DogSC.Mcp.csproj') -c Release -r win-x64 --nologo -v:q
if ($LASTEXITCODE) { throw 'MCP clean failed.' }
& $dotnet publish (Join-Path $PSScriptRoot 'Mcp\DogSC.Mcp.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $mcp
if ($LASTEXITCODE -or !(Test-Path -LiteralPath (Join-Path $mcp 'DogSC.Mcp.exe') -PathType Leaf)) {
    throw 'DogSC MCP build failed.'
}
Copy-Item -LiteralPath $FFmpegPath -Destination (Join-Path $staging 'ffmpeg.exe')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '使用说明.md') -Destination $staging
$licenses = Join-Path $staging 'licenses'
New-Item -Path $licenses -ItemType Directory -Force | Out-Null
Copy-Item -LiteralPath $FFmpegLicense -Destination (Join-Path $licenses 'FFmpeg-LICENSE.txt')
$info | Set-Content -Encoding utf8 -LiteralPath (Join-Path $licenses 'FFmpeg-version.txt')
$ffReadme = Join-Path $distribution 'README.txt'
if ((Test-Path -LiteralPath $ffReadme) -and ($info[0] -match 'gyan.dev')) {
    Copy-Item -LiteralPath $ffReadme -Destination (Join-Path $licenses 'FFmpeg-README.txt')
}
$assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'DogSC\obj\project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
$paths = @($assets.libraries.Values | Where-Object { $_.type -eq 'package' } | ForEach-Object { $_.path })
$paths += (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Capture\obj\project.assets.json') -Raw | ConvertFrom-Json -AsHashtable).libraries.Values.path
$paths += $assets.project.frameworks.Values.downloadDependencies | ForEach-Object {
    if ($_.name -eq 'Microsoft.NETCore.App.Runtime.win-x64') { $_.name + '/' + ($_.version -replace '[\[\]]','').Split(',')[0] }
}
foreach ($relative in ($paths | Where-Object { $_ -and $_ -notmatch '^\.\.' } | Sort-Object -Unique)) {
    foreach ($root in $assets.packageFolders.Keys) {
        $directory = Join-Path $root $relative
        if (!(Test-Path -LiteralPath $directory -PathType Container)) { continue }
        foreach ($file in (Get-ChildItem -LiteralPath $directory -File | Where-Object { $_.Name -match '^(LICENSE|NOTICE|THIRD-PARTY-NOTICES)(\.txt|\.md)?$' })) {
            $name = $relative.Replace('/','-') + '-' + $file.Name
            Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $licenses $name)
        }
        break
    }
}
if (Test-Path -LiteralPath $package) {
    $current = Get-Item -LiteralPath $package
    if ($current.FullName -ne [IO.Path]::GetFullPath($package) -or $current.LinkType -or
        !(Test-Path -LiteralPath (Join-Path $package 'DogSC.exe'))) {
        throw "Existing output folder is not a regular DogSC build: $package"
    }
    $backup = Join-Path $repository ('.tools\previous-build-' + [guid]::NewGuid().ToString('N'))
    New-Item -Path (Split-Path $backup) -ItemType Directory -Force | Out-Null
    Move-Item -LiteralPath $current.FullName -Destination $backup
}
if ((Get-Item -LiteralPath $staging).Parent.FullName -ne [IO.Path]::GetFullPath($dist)) { throw 'Unexpected staging location' }
Move-Item -LiteralPath $staging -Destination $package
Write-Output "Built $package\DogSC.exe"
if (!$NoZip) {
    $version = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup.Version
    $zip = Join-Path $dist "DogSC-v$version-windows-x64.zip"
    $tmp = Join-Path $dist ('.archive-' + [guid]::NewGuid().ToString('N') + '.zip')
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $tmp, [IO.Compression.CompressionLevel]::Optimal, $true)
    [IO.File]::Move($tmp, $zip, $true)
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  $(Split-Path -Leaf $zip)" | Set-Content -Encoding ascii -LiteralPath "$zip.sha256"
    Write-Output "Created $zip"
}
