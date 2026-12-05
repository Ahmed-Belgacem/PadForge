<#
    PadForge - OPTIONAL, run once: let PadForge start with no UAC prompt.

    PadForge.exe is marked "require administrator" because it opens the
    Interception keyboard/mouse driver and the HIDMaestro controller driver, both
    administrator-only. Launched the normal way, that means a UAC prompt every
    single time.

    This script instead registers a Windows scheduled task that runs PadForge with
    the highest privileges, and puts a shortcut on the Desktop that starts that
    task - so double-clicking the shortcut launches PadForge with no prompt.

    Run it once, as administrator:
        right-click this file  ->  "Run as administrator"

    To undo it, run it again as administrator with -Remove.

    (You never *need* this. PadForge works fine without it - you just get the usual
    UAC prompt each launch.)
#>

[CmdletBinding()]
param(
    # Undo: remove the task and the shortcut.
    [switch] $Remove
)

$ErrorActionPreference = 'Stop'

# The release folder is the parent of this script's own folder ("setup\").
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'PadForge.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    # ...or the script sits directly beside the exe.
    $exe = Join-Path $PSScriptRoot 'PadForge.exe'
    $root = $PSScriptRoot
}
if (-not (Test-Path -LiteralPath $exe)) {
    throw "PadForge.exe was not found next to this script, or in its parent folder."
}

$taskName = 'PadForge'
$shortcutName = 'PadForge (no UAC).lnk'
$desktop = [Environment]::GetFolderPath('Desktop')
$shortcut = Join-Path $desktop $shortcutName

if ($Remove) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $shortcut -Force -ErrorAction SilentlyContinue
    Write-Host "Removed the '$taskName' task and the Desktop shortcut."
    exit 0
}

$isAdmin = ([Security.Principal.WindowsPrincipal] `
    [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw 'Right-click this script and choose "Run as administrator".'
}

# The task runs PadForge directly, at the highest privilege level, in the user's
# interactive session. Because a task's privilege level is granted by the task, not
# by a UAC consent, launching it produces no prompt.
$action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $root
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" `
    -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)

Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal `
    -Settings $settings -Force | Out-Null
Write-Host "Registered the '$taskName' scheduled task (highest privileges, no prompt)."

# A Desktop shortcut that just starts that task.
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($shortcut)
$lnk.TargetPath = Join-Path $env:SystemRoot 'System32\schtasks.exe'
$lnk.Arguments = "/run /tn `"$taskName`""
$lnk.WorkingDirectory = $root
$lnk.IconLocation = "$exe,0"
$lnk.Description = 'Start PadForge with no UAC prompt'
$lnk.Save()
Write-Host "Created the Desktop shortcut: $shortcutName"

Write-Host ''
Write-Host 'Done. From now on, start PadForge with the "PadForge (no UAC)" shortcut.'
Write-Host '(A small window may flash for a moment - that is the shortcut asking'
Write-Host ' Windows to start the task; PadForge itself appears without a prompt.)'
