#Requires -Version 7.2
# Use disposable, separately marked directories on two actual volumes.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Previous,
    [Parameter(Mandatory)][string]$Current,
    [Parameter(Mandatory)][string]$SourceBase,
    [Parameter(Mandatory)][string]$DestinationBase
)
$ErrorActionPreference = 'Stop'
$source = (Get-Item -LiteralPath $SourceBase).FullName
$target = (Get-Item -LiteralPath $DestinationBase).FullName
if ([IO.Path]::GetPathRoot($source) -eq [IO.Path]::GetPathRoot($target)) { throw 'Two different drives are required.' }
$Previous = (Get-Item -LiteralPath $Previous).FullName
$Current = (Get-Item -LiteralPath $Current).FullName
$id = [Guid]::NewGuid().ToString('N')
$fixture = Join-Path $source "DogSC.Setup\Tests\$id"
$peer = Join-Path $target "DogSC.Setup\Tests\$id"
foreach ($dir in $fixture,$peer) {
    [void][IO.Directory]::CreateDirectory($dir)
    Set-Content -LiteralPath "$dir\.dogsc-fixture" -Value $id -Encoding ascii
}
function Invoke-CrossVolumeTest([string]$File,[string]$Location) {
    $options = @('--sandbox',('"' + $fixture + '"'))
    if ($Location) { $options += @('--destination',('"' + $Location + '"')) }
    $log = Join-Path $fixture ([Guid]::NewGuid().ToString('N') + '.log')
    $proc = Start-Process -WindowStyle Hidden -PassThru -FilePath $File -WorkingDirectory $fixture -ArgumentList $options -Environment @{TEMP=$target; TMP=$target} -RedirectStandardError $log
    if (!$proc.WaitForExit(240000) -or $proc.ExitCode -ne 0) { throw "Failed in $fixture. $(Get-Content $log -Raw)" }
}
$original = Join-Path $fixture 'LocalApplicationData\Programs\DogSC'
$custom = Join-Path $peer '我的 应用\DogSC'
$register = Join-Path $fixture 'Uninstall.txt'
Invoke-CrossVolumeTest $Previous
Set-Content -LiteralPath "$original\保留.txt" -Value $id
Invoke-CrossVolumeTest $Current $custom
if ((Get-Content -LiteralPath "$original\保留.txt") -ne $id -or
    @(Get-ChildItem -Force -LiteralPath $original).Count -ne 1 -or
    (Get-Content -LiteralPath $register) -notcontains "InstallLocation=$custom" -or
    !(Test-Path -LiteralPath "$custom\DogSC.exe")) { throw 'Failed cross-volume upgrade' }
$shell = New-Object -ComObject WScript.Shell
foreach ($shortcut in 'Programs\DogSC.lnk','DesktopDirectory\DogSC.lnk') {
    $link = $shell.CreateShortcut((Join-Path $fixture $shortcut))
    if ($link.TargetPath -ne "$custom\DogSC.exe" -or $link.WorkingDirectory -ne $custom) { throw 'Shortcut not updated' }
}
Write-Host 'PASS cross-volume upgrade, shortcuts, registration and user data'
Set-Content -LiteralPath "$custom\保留.txt" -Value $id
Invoke-CrossVolumeTest "$custom\Uninstall.exe"
# A running uninstaller on another volume relaunches from the fixture's own temp directory.
$until = (Get-Date).AddSeconds(150)
do {
    Start-Sleep -Milliseconds 300
    $left = @(Get-ChildItem -LiteralPath $custom -Force)
} while (((Test-Path -LiteralPath $register) -or $left.Count -ne 1) -and (Get-Date) -lt $until)
if ($left.Count -ne 1 -or (Get-Content "$custom\保留.txt") -ne $id -or
    (Get-Content "$original\保留.txt") -ne $id -or (Test-Path $register) -or
    (Test-Path "$fixture\Programs\DogSC.lnk") -or (Test-Path "$fixture\DesktopDirectory\DogSC.lnk")) {
    throw "Failed cross-volume uninstall in $fixture"
}
Write-Host 'PASS cross-volume uninstall and user data on both drives'
