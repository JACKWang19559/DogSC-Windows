#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Previous,[Parameter(Mandatory)][string]$Current)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$id = [guid]::NewGuid().ToString('N')
$sandbox = Join-Path $repo ".tools\v1\installer\Tests\$id"
[IO.Directory]::CreateDirectory($sandbox) | Out-Null
Set-Content -LiteralPath (Join-Path $sandbox '.dogsc-fixture') -Value $id -Encoding ascii
$root = Join-Path $sandbox 'LocalApplicationData\Programs\DogSC'
$desktop = Join-Path $sandbox 'DesktopDirectory\DogSC.lnk'
$menu = Join-Path $sandbox 'Programs\DogSC.lnk'
$register = Join-Path $sandbox 'Uninstall.txt'
$settings = Join-Path $sandbox 'LocalApplicationData\DogSC\settings.json'
$project = Join-Path $root '用户录屏\project.json'
$video = Join-Path $sandbox 'Videos\DogSC\录屏.mp4'
$exe = Join-Path $root 'DogSC.exe'
$uninstall = Join-Path $root 'Uninstall.exe'
function Invoke-IsolatedSetup([string]$File,[switch]$Fails) {
    $log = Join-Path $sandbox ([guid]::NewGuid().ToString('N') + '.log')
    $proc = Start-Process -FilePath $File -ArgumentList @('--sandbox',('"' + $sandbox + '"')) -RedirectStandardError $log -WindowStyle Hidden -PassThru
    if (!$proc.WaitForExit(180000)) { throw "Timed out in $sandbox" }
    if (($Fails -and $proc.ExitCode -ne 1) -or (!$Fails -and $proc.ExitCode -ne 0)) {
        throw "Sandbox setup failed ($($proc.ExitCode)) at $sandbox. $(Get-Content -LiteralPath $log -Raw)"
    }
}
function Confirm-Installation([string]$Setup) {
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Setup).FileVersion
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne $version) { throw 'Version mismatch' }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($path in $menu,$desktop) {
        if (!(Test-Path -LiteralPath $path) -or $shell.CreateShortcut($path).TargetPath -ne $exe) { throw "Invalid link $path" }
    }
    $values = Get-Content -LiteralPath $register
    if ($values -notcontains "InstallLocation=$root" -or $values -notcontains ('UninstallString="' + $uninstall + '"') -or
        $values -notcontains ('DisplayVersion=' + $version.Substring(0,$version.LastIndexOf('.')))) { throw 'Invalid registration' }
    $manifest = Get-Content -LiteralPath (Join-Path $root 'DogSC.install')
    foreach ($line in ($manifest | Select-Object -Skip 2)) {
        $hash, $name = $line.Split([char]9)
        $target = [IO.Path]::GetFullPath((Join-Path $root $name))
        if (!$target.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase) -or
            (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) { throw "File mismatch $name" }
    }
    Write-Host "PASS $version, $($manifest.Count-2) verified files, start menu and desktop shortcuts, sandbox registration"
}

Write-Host "Sandbox $sandbox"
Invoke-IsolatedSetup $Previous
Confirm-Installation $Previous
foreach ($sentinel in $settings,$project,$video) {
    [IO.Directory]::CreateDirectory((Split-Path $sentinel -Parent)) | Out-Null
    Set-Content -LiteralPath $sentinel -Value $id -Encoding utf8
}
# Simulate a user-modified packaged file to force rollback after the old files have been backed up.
$asset = Join-Path $root 'dog.png'
$bytes = [IO.File]::ReadAllBytes($asset)
Set-Content -LiteralPath $asset -Value $id -Encoding utf8
Invoke-IsolatedSetup $Current -Fails
if ((Get-Content -LiteralPath $asset) -ne $id) { throw 'Modified file was overwritten' }
[IO.File]::WriteAllBytes($asset,$bytes)
Confirm-Installation $Previous
Write-Host 'PASS refused overwrite and restored previous installation'
Invoke-IsolatedSetup $Current
Confirm-Installation $Current
Invoke-IsolatedSetup $Previous -Fails
Write-Host 'PASS refused downgrade'
Invoke-IsolatedSetup $uninstall
foreach ($sentinel in $settings,$project,$video) {
    if ((Get-Content -LiteralPath $sentinel) -ne $id) { throw "Lost user file $sentinel" }
}
foreach ($removed in $exe,$uninstall,$desktop,$menu,$register,(Join-Path $root 'DogSC.install')) {
    if (Test-Path -LiteralPath $removed) { throw "Uninstall left behind $removed" }
}
$left = Get-ChildItem -LiteralPath $root -Force -File -Recurse
if ($left.Count -ne 1 -or $left.FullName -ne $project) { throw 'Managed files left in app directory' }
Write-Host 'PASS uninstall, user projects and settings preserved'
