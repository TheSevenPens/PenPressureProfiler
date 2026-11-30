<#
.SYNOPSIS
  Builds the PenPressureProfiler Stream Deck plugin and installs it into the
  Stream Deck app for the current user.

.DESCRIPTION
  1. dotnet publish (self-contained, trimmed, single-file win-x64) into the
     .sdPlugin folder's bin\.
  2. Quits Stream Deck (the plugin exe is locked while it runs).
  3. Replaces %APPDATA%\Elgato\StreamDeck\Plugins\<plugin>.sdPlugin with this
     build. Only this plugin's folder is touched; profiles are left alone.
  4. Starts Stream Deck again.

.PARAMETER BuildOnly
  Publish into the .sdPlugin folder but don't install.
#>
param([switch]$BuildOnly)

$ErrorActionPreference = 'Stop'
$pluginName = 'com.thesevenpens.penpressureprofiler.sdPlugin'
$root       = $PSScriptRoot
$pluginSrc  = Join-Path $root $pluginName
$project    = Join-Path $root 'src\PenPressureProfiler.StreamDeck.csproj'

dotnet publish $project -c Release -o (Join-Path $pluginSrc 'bin')
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
if ($BuildOnly) { return }

$dest = Join-Path $env:APPDATA "Elgato\StreamDeck\Plugins\$pluginName"
$sdExe = 'C:\Program Files\Elgato\StreamDeck\StreamDeck.exe'

$sd = Get-Process StreamDeck -ErrorAction SilentlyContinue
if ($sd) {
    Write-Host 'Quitting Stream Deck...'
    $sd | Stop-Process
    $sd | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
}
# The plugin exe may outlive Stream Deck for a moment, and Windows can keep
# the exe locked briefly after it exits, so wait and retry the delete.
$plugin = Get-Process PenPressureProfiler.StreamDeck -ErrorAction SilentlyContinue
if ($plugin) {
    $plugin | Stop-Process -Force
    $plugin | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}
for ($i = 1; Test-Path $dest; $i++) {
    try { Remove-Item $dest -Recurse -Force -ErrorAction Stop }
    catch {
        if ($i -ge 10) { throw "Couldn't remove the old plugin folder: $_" }
        Start-Sleep -Milliseconds 500
    }
}
Copy-Item $pluginSrc $dest -Recurse
Write-Host "Installed to $dest"

if (Test-Path $sdExe) {
    Start-Process $sdExe
    Write-Host 'Started Stream Deck.'
} else {
    Write-Host 'Start the Stream Deck app to load the plugin.'
}
