#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$OutputDirectory,
    [switch]$Test,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$PreviousVersion = '0.4.0'
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $repository 'dist'
if (!$Version) { $Version = ([xml](Get-Content -Raw -LiteralPath "$PSScriptRoot\DogSC\DogSC.csproj")).Project.PropertyGroup.Version }
if (!$OutputDirectory) { $OutputDirectory = $dist }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$work = Join-Path $repository '.tools\v1\installer'
[IO.Directory]::CreateDirectory($work) | Out-Null
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
$dotnet = Join-Path $repository '.tools\dotnet\dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
$sdk = & $dotnet --version
if ($LASTEXITCODE) { throw 'The .NET SDK is required.' }
$compiler = Join-Path (Split-Path $dotnet -Parent) "sdk\$sdk\Roslyn\bincore\csc.dll"
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$source = Join-Path $PSScriptRoot 'Installer'

# Use the SDK's Roslyn compiler with the desktop framework already on Windows 11.
# The installer and uninstaller can both start without the application's own runtime.
function New-DogSCSetup([string]$Release, [string]$Out) {
    $zip = Join-Path $dist "DogSC-v$Release-windows-x64.zip"
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    if ((Get-Content -LiteralPath "$zip.sha256" -Raw).Split(' ')[0] -ne $hash) { throw "Archive checksum failed for $zip" }
    $stage = Join-Path $work ([guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entry = $archive.GetEntry('DogSC/DogSC.exe')
        if (!$entry) { throw 'Archive does not contain DogSC/DogSC.exe' }
        $app = Join-Path $stage 'DogSC.exe'
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $app)
        $actual = [Diagnostics.FileVersionInfo]::GetVersionInfo($app).FileVersion
        if ($actual -ne "$Release.0" -and $actual -ne $Release) { throw "Expected $Release, found $actual." }
    }
    finally { $archive.Dispose() }
    $build = Join-Path $stage 'Build.cs'
    @"
using System.Reflection;
[assembly:AssemblyTitle("DogSC Windows")]
[assembly:AssemblyProduct("DogSC")]
[assembly:AssemblyVersion("$Release.0")]
[assembly:AssemblyFileVersion("$Release.0")]
namespace DogSC.Setup { static class Build { public const string Version="$Release", Hash="$hash"; } }
"@ | Set-Content -LiteralPath $build -Encoding utf8
    $options = @('/nologo','/noconfig','/nostdlib+','/target:winexe','/platform:x64','/optimize+','/deterministic',
        '/langversion:latest','/codepage:65001',"/win32manifest:$source\app.manifest","/win32icon:$PSScriptRoot\DogSC\DogSC.ico")
    foreach ($ref in 'mscorlib','System','System.Core','System.Windows.Forms','System.Drawing','System.IO.Compression','Microsoft.CSharp') {
        $options += "/reference:$fx\$ref.dll"
    }
    # Both setup and uninstall must render before or after the app directory exists.
    foreach ($asset in 'MiSans-Regular.otf','MiSans-Semibold.otf','Inter-Regular.ttf','MiSans-LICENSE.txt','Inter-LICENSE.txt') {
        $options += "/resource:$PSScriptRoot\DogSC\Fonts\$asset,$asset"
    }
    $files = @($build, "$source\Program.cs", "$source\Installer.cs")
    $stub = Join-Path $stage 'Uninstall.exe'
    & $dotnet $compiler @options "/out:$stub" @files
    if ($LASTEXITCODE) { throw 'Uninstaller build failed.' }
    $name = "DogSC-v$Release-windows-x64-setup.exe"
    $built = Join-Path $stage $name
    & $dotnet $compiler @options "/out:$built" "/resource:$zip,DogSC.zip" "/resource:$stub,Uninstall.exe" @files
    if ($LASTEXITCODE) { throw 'Installer build failed.' }
    $dest = Join-Path $Out $name
    [IO.File]::Move($built, $dest, $true)
    $digest = (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash
    "$digest  $name" | Set-Content -LiteralPath "$dest.sha256" -Encoding ascii
    Write-Host "Built $dest"
}

function Get-PreviousDogSCSetup([string]$Release) {
    $name = "DogSC-v$Release-windows-x64-setup.exe"
    # The work directory can contain a fixture compiled by this script. Only
    # consider published installers when looking for the previous release.
    foreach ($folder in (@($dist,$OutputDirectory) | Select-Object -Unique)) {
        if ([IO.Path]::GetFullPath($folder).TrimEnd('\') -eq [IO.Path]::GetFullPath($work).TrimEnd('\')) { continue }
        $candidate = Join-Path $folder $name
        if (!(Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        if (!(Test-Path -LiteralPath "$candidate.sha256" -PathType Leaf)) {
            Write-Warning "Ignoring $name without its .sha256 file."
            continue
        }
        $expected = ((Get-Content -LiteralPath "$candidate.sha256" -Raw).Trim() -split '\s+')[0]
        if ($expected -notmatch '^[a-fA-F0-9]{64}$' -or
            (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -ne $expected) {
            throw "Previous installer checksum failed for $name."
        }
        $actual = [Diagnostics.FileVersionInfo]::GetVersionInfo($candidate).FileVersion
        if ($actual -ne "$Release.0" -and $actual -ne $Release) { throw "Expected installer $Release, found $actual." }
        Write-Host "Testing with the existing $name (SHA-256 and file version verified)."
        return $candidate
    }
    # Old releases may only have a portable ZIP. Do not put this test fixture
    # alongside release packages or present it as the previously shipped setup.
    Write-Warning "Simulated previous installation: using the $Release ZIP with today's installer code."
    $fixture = Join-Path $work ('simulated-' + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    New-DogSCSetup $Release $fixture | Out-Host
    return Join-Path $fixture $name
}

New-DogSCSetup $Version $OutputDirectory
if ($Test) {
    if ([version]$PreviousVersion -ge [version]$Version) { throw 'Choose a previous version older than the target.' }
    $previous = Get-PreviousDogSCSetup $PreviousVersion
    & "$source\Test.ps1" -Previous $previous -Current (Join-Path $OutputDirectory "DogSC-v$Version-windows-x64-setup.exe")
}
