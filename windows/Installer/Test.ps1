#Requires -Version 7.2
[CmdletBinding()]
param(
    [string]$Previous,
    [Parameter(Mandatory)][string]$Current,
    [ValidateSet('All','Upgrade','Custom','Migration')][string]$Scenario = 'All'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$Current = (Get-Item -LiteralPath $Current).FullName
if ($Scenario -ne 'Custom') {
    if (!$Previous) { throw 'Specify -Previous for upgrade and migration tests, or use -Scenario Custom.' }
    $Previous = (Get-Item -LiteralPath $Previous).FullName
    if ([version][Diagnostics.FileVersionInfo]::GetVersionInfo($Previous).FileVersion -ge
        [version][Diagnostics.FileVersionInfo]::GetVersionInfo($Current).FileVersion) {
        throw 'Expected the previous installer to be older than the current installer.'
    }
}

function Invoke-IsolatedSetup([string]$File,[string]$Destination,[switch]$Fails,[string]$ExpectedError) {
    $log = Join-Path $sandbox ([guid]::NewGuid().ToString('N') + '.log')
    $arguments = @('--sandbox',('"' + $sandbox + '"'))
    if ($PSBoundParameters.ContainsKey('Destination')) {
        # Pass the literal argument. A relative path must reach setup unmodified.
        $arguments += @('--destination',('"' + $Destination + '"'))
    }
    $proc = Start-Process -FilePath $File -WorkingDirectory $sandbox -ArgumentList $arguments -RedirectStandardError $log -WindowStyle Hidden -PassThru
    if (!$proc.WaitForExit(180000)) { throw "Timed out in $sandbox" }
    $proc.WaitForExit() # Drain the redirected error stream before checking the reason for failure.
    if (($Fails -and $proc.ExitCode -ne 1) -or (!$Fails -and $proc.ExitCode -ne 0)) {
        throw "Sandbox setup failed ($($proc.ExitCode)) at $sandbox. $(Get-Content -LiteralPath $log -Raw)"
    }
    if ($ExpectedError -and !(Select-String -LiteralPath $log -SimpleMatch $ExpectedError -Quiet)) {
        throw "Expected an error mentioning $ExpectedError. Check $log"
    }
}

function Confirm-Installation([string]$Setup,[string]$Root,[string]$ForeignDesktopTarget) {
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Setup).FileVersion
    $release = ([version]$version).ToString(3)
    $exe = Join-Path $Root 'DogSC.exe'
    $uninstall = Join-Path $Root 'Uninstall.exe'
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne $version) { throw 'Version mismatch' }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($path in $menu,$desktop) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing link $path" }
        $link = $shell.CreateShortcut($path)
        if ($path -eq $desktop -and $ForeignDesktopTarget) {
            if ($link.TargetPath -ne $ForeignDesktopTarget) { throw 'Rollback replaced an unrelated desktop shortcut' }
            continue
        }
        if ($link.TargetPath -ne $exe -or $link.WorkingDirectory -ne $Root -or
            ($link.IconLocation -replace ',\s*0$','').Trim('"') -ne $exe) { throw "Invalid link $path" }
    }
    $values = Get-Content -LiteralPath $register
    if ($values -notcontains "InstallLocation=$Root" -or $values -notcontains "DisplayIcon=$exe" -or
        $values -notcontains ('UninstallString="' + $uninstall + '"') -or
        $values -notcontains "DisplayVersion=$release") { throw 'Invalid registration' }
    $manifest = Get-Content -LiteralPath (Join-Path $Root 'DogSC.install')
    if ($manifest.Count -lt 4 -or $manifest[1] -ne $release -or !(Test-Path -LiteralPath $uninstall -PathType Leaf)) {
        throw 'Incomplete installation'
    }
    foreach ($line in ($manifest | Select-Object -Skip 2)) {
        $hash, $name = $line.Split([char]9)
        $target = [IO.Path]::GetFullPath((Join-Path $Root $name))
        if (!$target.StartsWith($Root + '\',[StringComparison]::OrdinalIgnoreCase) -or
            (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) { throw "File mismatch $name" }
    }
    Write-Host "PASS $version, $($manifest.Count-2) verified files, start menu and desktop shortcuts, sandbox registration"
}

function New-TestUserFile([string]$Path) {
    [IO.Directory]::CreateDirectory((Split-Path $Path -Parent)) | Out-Null
    [IO.File]::WriteAllText($Path,$id)
}
function Confirm-TestUserFile([string]$Path) {
    if ([IO.File]::ReadAllText($Path) -cne $id) { throw "Lost or modified user file $Path" }
}
function Confirm-Absent([string[]]$Paths) {
    foreach ($path in $Paths) {
        if (Test-Path -LiteralPath $path) { throw "Unexpected file or directory $path" }
    }
}
function Confirm-OnlyUserFile([string]$Root,[string]$Path) {
    Confirm-TestUserFile $Path
    $left = @(Get-ChildItem -LiteralPath $Root -Force -File -Recurse)
    if ($left.Count -ne 1 -or $left[0].FullName -ne $Path) { throw "Managed files left in $Root" }
}

$cases = if ($Scenario -eq 'All') { 'Upgrade','Custom','Migration' } else { $Scenario }
foreach ($case in $cases) {
    $id = [guid]::NewGuid().ToString('N')
    $sandbox = Join-Path $repo ".tools\v1\installer\Tests\$id"
    [IO.Directory]::CreateDirectory($sandbox) | Out-Null
    Set-Content -LiteralPath (Join-Path $sandbox '.dogsc-fixture') -Value $id -Encoding ascii
    $default = Join-Path $sandbox 'LocalApplicationData\Programs\DogSC'
    $custom = Join-Path $sandbox '自定义 应用目录\DogSC 中文版'
    $desktop = Join-Path $sandbox 'DesktopDirectory\DogSC.lnk'
    $menu = Join-Path $sandbox 'Programs\DogSC.lnk'
    $register = Join-Path $sandbox 'Uninstall.txt'
    $settings = Join-Path $sandbox 'LocalApplicationData\DogSC\settings.json'
    $video = Join-Path $sandbox 'Videos\DogSC\录屏.mp4'
    $foreign = Join-Path $sandbox '已有 文件'
    $foreignFile = Join-Path $foreign '重要文件.txt'
    $original = if ($case -eq 'Custom') { $custom } else { $default }
    $project = Join-Path $original '用户录屏\project.json'
    Write-Host "Sandbox $case $sandbox"

    if ($case -eq 'Custom') {
        New-TestUserFile $foreignFile
        # The sibling shares the full fixture prefix but is outside its boundary.
        # Both invalid paths resolve under the isolated Tests directory, even on regression.
        $relative = '相对 目录'
        $outside = $sandbox + '-outside'
        foreach ($invalid in $foreign,$relative,$outside,($sandbox + '\..\' + $id + '-outside')) {
            Invoke-IsolatedSetup $Current -Destination $invalid -Fails
            Confirm-OnlyUserFile $foreign $foreignFile
            Confirm-Absent @($default,$custom,$menu,$desktop,$register,$outside,(Join-Path $sandbox $relative))
        }
        Write-Host 'PASS refused unrelated nonempty, relative and out-of-fixture paths'
        [IO.Directory]::CreateDirectory($custom) | Out-Null
        Invoke-IsolatedSetup $Current -Destination $custom
        Confirm-Installation $Current $custom
        Confirm-Absent @($default)
        Write-Host 'PASS first install into a custom directory with spaces and Chinese characters'
    } else {
        Invoke-IsolatedSetup $Previous
        Confirm-Installation $Previous $default
    }
    foreach ($sentinel in $settings,$project,$video) { New-TestUserFile $sentinel }

    if ($case -eq 'Upgrade') {
        # A modified package file forces rollback after the old files have been backed up.
        $asset = Join-Path $default 'dog.png'
        $bytes = [IO.File]::ReadAllBytes($asset)
        New-TestUserFile $asset
        Invoke-IsolatedSetup $Current -Fails
        Confirm-TestUserFile $asset
        [IO.File]::WriteAllBytes($asset,$bytes)
        Confirm-Installation $Previous $default
        Write-Host 'PASS refused overwrite and restored previous installation'
        Invoke-IsolatedSetup $Current
        Confirm-Installation $Current $default
        Invoke-IsolatedSetup $Previous -Fails
        Confirm-Installation $Current $default
        Write-Host 'PASS in-place upgrade and refused downgrade'
        $active = $default
    } elseif ($case -eq 'Custom') {
        # No destination argument: use the non-default location from registration.
        Invoke-IsolatedSetup $Current
        Confirm-Installation $Current $custom
        Confirm-Absent @($default)
        Confirm-OnlyUserFile $foreign $foreignFile
        Write-Host 'PASS retained the registered custom directory on reinstall'
        $active = $custom
    } else {
        New-TestUserFile $foreignFile
        Invoke-IsolatedSetup $Current -Destination $foreign -Fails
        Confirm-OnlyUserFile $foreign $foreignFile
        Confirm-Installation $Previous $default

        # Trigger a late failure after the installer has updated the start menu.
        # Keep the original .lnk bytes so even a failed assertion restores the fixture.
        $notepad = Join-Path ([Environment]::SystemDirectory) 'notepad.exe'
        if (!(Test-Path -LiteralPath $notepad -PathType Leaf)) { throw 'System notepad.exe is required for this fixture' }
        $savedDesktop = [IO.File]::ReadAllBytes($desktop)
        try {
            $shell = New-Object -ComObject WScript.Shell
            $conflict = $shell.CreateShortcut($desktop)
            $conflict.TargetPath = $notepad
            $conflict.WorkingDirectory = [Environment]::SystemDirectory
            $conflict.IconLocation = $notepad + ',0'
            $conflict.Save()
            $conflictHash = (Get-FileHash -LiteralPath $desktop -Algorithm SHA256).Hash

            Invoke-IsolatedSetup $Current -Destination $custom -Fails -ExpectedError 'DesktopDirectory\DogSC.lnk'
            Confirm-Installation $Previous $default -ForeignDesktopTarget $notepad
            if ((Get-FileHash -LiteralPath $desktop -Algorithm SHA256).Hash -ne $conflictHash) {
                throw 'The conflicting shortcut was modified'
            }
            foreach ($sentinel in $settings,$project,$video) { Confirm-TestUserFile $sentinel }
            if ((Test-Path -LiteralPath $custom) -and
                (!(Test-Path -LiteralPath $custom -PathType Container) -or
                 (Get-ChildItem -LiteralPath $custom -Force | Select-Object -First 1))) {
                throw "Rollback left the migration destination nonempty: $custom"
            }
            Write-Host 'PASS desktop shortcut conflict rolled back the migration and left the target reusable'
        } finally {
            [IO.File]::WriteAllBytes($desktop,$savedDesktop)
        }

        # Retry the same destination without touching the target directory.
        Invoke-IsolatedSetup $Current -Destination $custom
        Confirm-Installation $Current $custom
        Confirm-OnlyUserFile $default $project
        Confirm-OnlyUserFile $foreign $foreignFile
        $newProject = Join-Path $custom '用户录屏\project.json'
        New-TestUserFile $newProject
        Write-Host 'PASS changed location during upgrade, removed old managed files and preserved original data'
        $active = $custom
    }

    foreach ($sentinel in $settings,$project,$video) { Confirm-TestUserFile $sentinel }
    Invoke-IsolatedSetup (Join-Path $active 'Uninstall.exe')
    Confirm-Absent @($desktop,$menu,$register)
    foreach ($sentinel in $settings,$video) { Confirm-TestUserFile $sentinel }
    Confirm-OnlyUserFile $original $project
    if ($case -eq 'Migration') { Confirm-OnlyUserFile $active $newProject }
    if ($case -eq 'Custom') { Confirm-Absent @($default) }
    if ($case -ne 'Upgrade') { Confirm-OnlyUserFile $foreign $foreignFile }
    Write-Host "PASS $case uninstall, user projects and settings preserved"
}
