# Runs only on a disposable GitHub-hosted Windows image with an empty profile.
$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted" -or $env:RUNNER_OS -ne "Windows") {
    throw "This integration test requires a disposable GitHub Windows runner."
}
$env:CODEX_HOME = Join-Path $env:RUNNER_TEMP ("test-" + [guid]::NewGuid())
Add-Type -AssemblyName System.Windows.Forms
[Windows.Forms.Application]::EnableVisualStyles()
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path "build/MacDesk-Setup.exe").Path)
$paths = $assembly.GetType("MacDesk.Paths", $true)
$directory = $paths.GetField("Home").GetValue($null)
$shortcut = $paths.GetProperty("Link").GetValue($null)
if ((Test-Path $directory) -or (Test-Path $shortcut)) { throw "Requires clean profile" }
$type = $assembly.GetType("MacDesk.PanelWindow", $true)
$panel = [Activator]::CreateInstance($type)
function Get-PanelField([string] $Name) {
    $type.GetField($Name, [Reflection.BindingFlags]"NonPublic,Instance").GetValue($panel)
}
function Wait-PanelState([scriptblock] $Ready) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        [Windows.Forms.Application]::DoEvents()
        if (& $Ready) { return }
        Start-Sleep -Milliseconds 40
    } while ($timer.Elapsed.TotalSeconds -lt 55)
    throw ("Panel timed out. " + (Get-PanelField message).Text)
}
try {
    $panel.Show()
    Wait-PanelState { (Get-PanelField main).Enabled }
    if (Get-PanelField chinese) { (Get-PanelField language).PerformClick() }
    (Get-PanelField timed).Checked = $true
    (Get-PanelField main).PerformClick()
    Wait-PanelState { !(Get-PanelField busy) -and !(Get-PanelField checking) -and (Get-PanelField checkedOnce) }
    if (!(Get-PanelField test).Enabled) { throw (Get-PanelField message).Text }
    if (!(Test-Path $shortcut) -or !(Test-Path "$env:CODEX_HOME/config.toml")) {
        throw "Missing shortcut or configuration"
    }
    Write-Output (Get-PanelField message).Text
    (Get-PanelField test).PerformClick()
    Wait-PanelState { !(Get-PanelField testing) }
    $notice = (Get-PanelField message).Text
    if (!$notice.StartsWith("Self-test passed")) { throw $notice }
    Write-Output $notice
    (Get-PanelField language).PerformClick()
    if (!(Get-PanelField chinese)) { throw "Language switch failed" }
    (Get-PanelField pause).PerformClick()
    if ((Get-PanelField any) -or !(Get-PanelField readable)) { throw "Pause failed" }
    Write-Output "PASS language switch and global pause"
} finally {
    (Get-PanelField pause).PerformClick()
    $panel.Close()
    $panel.Dispose()
}
$assembly.GetType("MacDesk.Installation").GetMethod("Remove").Invoke($null, [object[]]@(,$null))
if ((Test-Path $shortcut) -or (Test-Path ($paths.GetField("Installed").GetValue($null)))) {
    throw "Uninstall left files"
}
Write-Output "PASS native uninstall"
