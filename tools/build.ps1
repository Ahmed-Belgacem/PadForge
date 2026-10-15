<#
  Build PadForge, then prove the result is 64-bit.

  Why this exists: the Interception filter is an x64 native DLL
  (interception.dll). If a PadForge process is 32-bit, its first P/Invoke into
  that DLL fails with 0x8007000B ("an attempt was made to load a program with an
  incorrect format") - and the failure is easy to miss, because the tool just
  dies quietly at startup.

  That is not hypothetical. PadForge.Cli.exe was silently built as a 32-bit
  apphost by the 32-bit SDK host, so 'capture --hide' died instantly and a whole
  Raw Input experiment read as three identical "LIVE" baselines. The run looked
  like a real result and was actually nothing. Nothing in the build complained.

  Directory.Build.props pins <PlatformTarget>x64</PlatformTarget> so the output
  architecture is correct on its own. This script is the *detector* to go with
  that *preventer*: it parses each produced PE header and fails loudly if
  anything that has to load interception.dll is not x86-64.

  Usage (from anywhere):
    powershell -ExecutionPolicy Bypass -File tools\build.ps1
    powershell -ExecutionPolicy Bypass -File tools\build.ps1 -VerifyOnly
    powershell -ExecutionPolicy Bypass -File tools\build.ps1 -What cli
    powershell -ExecutionPolicy Bypass -File tools\build.ps1 -Root "..\..\PadForge-Final"
#>

[CmdletBinding()]
param(
    # Which projects to build. 'all' = CLI + GUI.
    [ValidateSet('all', 'app', 'cli')]
    [string] $What = 'all',

    # Skip building and only re-check whatever is already on disk.
    [switch] $VerifyOnly,

    # Repo root to build in. Defaults to the repo this script lives in.
    [string] $Root
)

$ErrorActionPreference = 'Stop'

if (-not $Root) {
    $Root = Split-Path -Parent $PSScriptRoot
}
$Root = (Resolve-Path -LiteralPath $Root).Path

# The x64 .NET install on this machine carries runtimes but no SDK, so the build
# host is the 32-bit one. That is fine: only the *output* architecture matters,
# and Directory.Build.props pins that.
$dotnet = 'C:\Program Files (x86)\dotnet\dotnet.exe'
$dotnetOk = Test-Path -LiteralPath $dotnet

$env:DOTNET_ROLL_FORWARD = 'LatestMajor'

# --- expect x64 in these -----------------------------------------------------
# PE machine values, from the COFF header.
$PE_X64 = 0x8664
$PE_I386 = 0x014C

function Get-PeMachine {
    <# Reads the COFF machine field of a PE file. Returns $null for something
       that is not a PE, so a stray text file never fails the check. #>
    param([string] $Path)

    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 0x40) { return $null }
    if ($bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { return $null }   # 'MZ'

    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($peOffset -le 0 -or $peOffset + 6 -gt $bytes.Length) { return $null }
    if ($bytes[$peOffset] -ne 0x50 -or $bytes[$peOffset + 1] -ne 0x45) { return $null }  # 'PE'

    return [BitConverter]::ToUInt16($bytes, $peOffset + 4)
}

function Format-Machine {
    param($Machine)
    switch ($Machine) {
        $PE_X64 { 'x86-64' }
        $PE_I386 { 'i386 (32-bit)' }
        0xAA64 { 'arm64' }
        $null { 'not a PE' }
        default { ('0x{0:X4}' -f $Machine) }
    }
}

# --- build -------------------------------------------------------------------
function Invoke-Build {
    param([string] $Project, [string[]] $ExtraArgs)

    if (-not $dotnetOk) { throw "dotnet not found at $dotnet" }
    if (-not (Test-Path -LiteralPath $Project)) { throw "project not found: $Project" }

    $label = Split-Path -Leaf (Split-Path -Parent $Project)
    Write-Host ""
    Write-Host "-- building $label" -ForegroundColor Cyan

    $buildArgs = @('build', $Project, '-c', 'Release', '-v', 'q', '--nologo') + $ExtraArgs
    & $dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { throw "build failed for $Project (exit $LASTEXITCODE)" }
}

if (-not $VerifyOnly) {
    if ($What -in 'all', 'app') {
        # The GUI pins RuntimeIdentifier=win-x64 itself; kept here so one command
        # reproduces the exact publish the user runs.
        Invoke-Build (Join-Path $Root 'src\PadForge.App\PadForge.App.csproj') @('-r', 'win-x64')
    }
    if ($What -in 'all', 'cli') {
        Invoke-Build (Join-Path $Root 'src\PadForge.Cli\PadForge.Cli.csproj') @()
    }
}

# --- verify ------------------------------------------------------------------
# Everything a user can launch, plus the native DLL they depend on. We scan the
# whole bin tree rather than a fixed list so a new output folder cannot hide.
Write-Host ""
Write-Host "-- checking architecture" -ForegroundColor Cyan

$binRoots = @()
foreach ($proj in 'PadForge.App', 'PadForge.Cli', 'PadForge.Core') {
    $bin = Join-Path $Root "src\$proj\bin"
    if (Test-Path -LiteralPath $bin) { $binRoots += $bin }
}

if ($binRoots.Count -eq 0) {
    throw "no build output found under $Root\src\*\bin - build first (drop -VerifyOnly)."
}

# Filter by hand: -Include/-Exclude are silently ignored alongside -LiteralPath,
# which would drag every .deps.json and third-party AnyCPU .dll into the check.
$targets = foreach ($bin in $binRoots) {
    Get-ChildItem -LiteralPath $bin -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -eq '.exe' -or $_.Name -eq 'interception.dll' }
}

if (-not $targets) {
    throw "no .exe or interception.dll found under the bin folders - did the build really run?"
}

$bad = @()
foreach ($file in ($targets | Sort-Object FullName -Unique)) {
    $machine = Get-PeMachine $file.FullName
    $text = Format-Machine $machine
    $relative = $file.FullName.Substring($Root.Length).TrimStart('\')

    if ($machine -ne $PE_X64) {
        $bad += $relative
        Write-Host ("  FAIL  {0,-12} {1}" -f $text, $relative) -ForegroundColor Red
    }
    else {
        Write-Host ("  ok    {0,-12} {1}" -f $text, $relative)
    }
}

Write-Host ""
if ($bad.Count -gt 0) {
    Write-Host "NOT 64-BIT - these would fail to load interception.dll (0x8007000B):" -ForegroundColor Red
    foreach ($item in $bad) { Write-Host "  $item" -ForegroundColor Red }
    Write-Host ""
    Write-Host "Check that Directory.Build.props is present at the repo root and that the" -ForegroundColor Yellow
    Write-Host "project you added it to has not overridden PlatformTarget." -ForegroundColor Yellow
    exit 1
}

Write-Host "All $($targets.Count) binary(ies) are x86-64." -ForegroundColor Green
exit 0
