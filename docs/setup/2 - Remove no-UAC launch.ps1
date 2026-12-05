<#
    PadForge - undo the optional no-UAC launcher.

    Removes the "PadForge" scheduled task and the "PadForge (no UAC)" Desktop
    shortcut that "1 - Install no-UAC launch (optional).ps1" created.

    Run it as administrator: right-click this file -> "Run as administrator".

    Doing this does not touch PadForge itself - it only takes away the shortcut and
    the task. PadForge keeps working exactly as before, with its usual UAC prompt.
#>

[CmdletBinding()]
param()

& (Join-Path $PSScriptRoot '1 - Install no-UAC launch (optional).ps1') -Remove
