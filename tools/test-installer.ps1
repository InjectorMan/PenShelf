<#
.SYNOPSIS
Installs PenShelf from a built Setup.exe, checks it starts, uninstalls it and checks the user's data survived.
.DESCRIPTION
The installer replaces and removes its whole %LOCALAPPDATA%\<PackId> folder, so the app's data and backups in
%LOCALAPPDATA%\PenShelf must stay out of it. The release workflow runs this on a clean machine. Run it locally only
when no PenShelf is installed or running: it installs and uninstalls the real app for the current user.
#>
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $PackId
)
$ErrorActionPreference = 'Stop'

$install = Join-Path $env:LOCALAPPDATA $PackId
$data = Join-Path $env:LOCALAPPDATA 'PenShelf'
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$PackId"

function Wait-Until([scriptblock] $Condition, [string] $What, [int] $Seconds = 60) {
    $until = (Get-Date).AddSeconds($Seconds)
    while (-not (& $Condition)) {
        if ((Get-Date) -gt $until) { throw "Timed out waiting: $What" }
        Start-Sleep -Milliseconds 500
    }
}

function Assert-MarkerKept([string] $When) {
    if (-not (Test-Path $marker) -or (Get-Content $marker -Raw) -ne $content) { throw "User data was lost after $When" }
    Write-Host "User data kept after $When"
}

if (Test-Path $install) { throw "$install already exists" }
if (Get-Process PenShelf -ErrorAction Ignore) { throw 'PenShelf is running; close it first' }

# Stands for the user's backups.
$content = [guid]::NewGuid().ToString()
$marker = Join-Path $data "backups\installer-test-$content.txt"
New-Item -ItemType Directory -Force (Split-Path $marker) | Out-Null
Set-Content $marker $content -NoNewline

try {
    $process = Start-Process $Setup -ArgumentList '--silent' -PassThru -Wait
    if ($process.ExitCode -ne 0) { throw "Setup failed with exit code $($process.ExitCode)" }
    $exe = Join-Path $install 'current\PenShelf.exe'
    if (-not (Test-Path $exe)) { throw "$exe was not installed" }
    if (-not (Test-Path $uninstallKey)) { throw 'The app is not registered for uninstalling' }
    Write-Host "Installed $((Get-Item $exe).VersionInfo.ProductVersion)"
    Assert-MarkerKept 'install'

    $app = Start-Process $exe -PassThru
    Wait-Until { $app.Refresh(); $app.HasExited -or $app.MainWindowHandle -ne 0 } 'the main window'
    if ($app.HasExited) { throw "The app exited with code $($app.ExitCode)" }
    Write-Host 'The app started'
    $app.CloseMainWindow() | Out-Null
    if (-not $app.WaitForExit(40000)) { throw 'The app did not close' }

    Start-Process (Join-Path $install 'Update.exe') -ArgumentList '--uninstall', '--silent' -Wait
    Wait-Until { -not (Test-Path $exe) -and -not (Test-Path $uninstallKey) } 'the uninstall'
    Assert-MarkerKept 'uninstall'
    Write-Host 'Uninstalled'
}
finally {
    Remove-Item $marker -Force -ErrorAction Ignore
}
