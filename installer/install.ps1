# Dumpster Co-op installer.
#
#   install.bat              install or update
#   uninstall.bat            remove the mod
#   install.bat -GameDir X   use this game folder instead of looking for it
#
# Changes no game file. It adds the mod loader (BepInEx) and the mod, and writes down every file it added,
# so that uninstalling removes those and nothing else.
param(
    [switch]$Uninstall,
    [string]$GameDir = "",
    [switch]$NoPause,
    [switch]$SkipRunningCheck
)
$ErrorActionPreference = "Stop"
$AppId     = "3875750"
$Exe       = "DDS.exe"
$KnownGame = "805870ebf33fdbffe82dfdefbdde484cf3d7d4faaa4fe77ca8dddb4ef2a57232"   # Assembly-CSharp.dll of 1.3.2
$LoaderSha = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755"   # BepInEx_win_x64_5.4.23.6.zip
$Here      = $PSScriptRoot
$Root      = Split-Path -Parent $Here
$Loader    = Join-Path $Here "BepInEx_win_x64_5.4.23.6.zip"
$Plugin    = Join-Path $Root "DumpsterCoop.dll"
$ListName  = "dumpster-coop-files.txt"

function Say($m, $c = "Gray") { Write-Host "  $m" -ForegroundColor $c }
function Done($code) { if (-not $NoPause) { Write-Host ""; Read-Host "  Press Enter to close" | Out-Null }; exit $code }
function Fail($m) { Say $m "Red"; Done 1 }
function Sha($f) { (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLower() }

function Find-Game {
    if ($GameDir) { return $GameDir }
    $roots = @()
    foreach ($key in "HKCU:\Software\Valve\Steam", "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam") {
        try {
            $p = Get-ItemProperty $key -ErrorAction Stop
            foreach ($v in $p.SteamPath, $p.InstallPath) { if ($v) { $roots += ($v -replace "/", "\") } }
        } catch {}
    }
    $roots += "${env:ProgramFiles(x86)}\Steam"
    $libs = @()
    foreach ($r in ($roots | Select-Object -Unique)) {
        $libs += $r
        $vdf = Join-Path $r "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdf) {
            foreach ($l in (Get-Content -LiteralPath $vdf)) { if ($l -match '"path"\s+"([^"]+)"') { $libs += ($Matches[1] -replace "\\\\", "\") } }
        }
    }
    foreach ($lib in ($libs | Select-Object -Unique)) {
        $acf = Join-Path $lib "steamapps\appmanifest_$AppId.acf"
        if ((Test-Path -LiteralPath $acf) -and ((Get-Content -LiteralPath $acf -Raw) -match '"installdir"\s+"([^"]+)"')) {
            $d = Join-Path $lib ("steamapps\common\" + $Matches[1])
            if (Test-Path -LiteralPath (Join-Path $d $Exe)) { return $d }
        }
    }
    return ""
}

Write-Host ""
Say "DUMPSTER CO-OP" "Yellow"
Say "Co-op for Dumpster Diving Simulator. Unofficial mod." "DarkGray"
Write-Host ""

$game = Find-Game
if (-not $game -or -not (Test-Path -LiteralPath (Join-Path $game $Exe))) {
    Fail 'Could not find Dumpster Diving Simulator. Run: install.bat -GameDir "C:\path\to\the\game"'
}
Say "Game folder: $game" "DarkGray"
if (-not $SkipRunningCheck -and (Get-Process -Name "DDS" -ErrorAction SilentlyContinue)) { Fail "The game is running. Close it and try again." }

$list = Join-Path $game $ListName
$core = Join-Path (Join-Path (Join-Path $game "BepInEx") "core") "BepInEx.dll"
$dest = Join-Path (Join-Path (Join-Path $game "BepInEx") "plugins") "DumpsterCoop"

if ($Uninstall) {
    if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
    $kept = $false
    if (Test-Path -LiteralPath $list) {
        # Other mods need the loader, so it stays if there are any.
        $plugins = Split-Path -Parent $dest
        $others = @(Get-ChildItem -LiteralPath $plugins -Recurse -File -ErrorAction SilentlyContinue)
        if ($others.Count -gt 0) { $kept = $true }
        else {
            $full = [IO.Path]::GetFullPath($game).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
            foreach ($rel in (Get-Content -LiteralPath $list)) {
                if (-not $rel) { continue }
                $f = [IO.Path]::GetFullPath((Join-Path $game $rel))
                if (-not $f.StartsWith($full, [StringComparison]::OrdinalIgnoreCase)) { continue }
                if (Test-Path -LiteralPath $f -PathType Leaf) { Remove-Item -LiteralPath $f -Force }
            }
        }
        Remove-Item -LiteralPath $list -Force
    }
    Say "The mod is removed. Your saves were not touched." "Green"
    if ($kept) { Say "The mod loader stays, because other mods use it." }
    Done 0
}

foreach ($f in $Plugin, $Loader) { if (-not (Test-Path -LiteralPath $f)) { Fail "Missing file: $f. Unpack the whole zip first." } }
if ((Sha $Loader) -ne $LoaderSha) { Fail "The mod loader file is damaged. Download the zip again." }
$managed = Join-Path (Join-Path (Join-Path $game "DDS_Data") "Managed") "Assembly-CSharp.dll"
if ((Sha $managed) -ne $KnownGame) {
    Say "This mod version was made for game version 1.3.2, and yours is different." "Yellow"
    Say "It will be installed. The game asks you in the main menu whether you want to try co-op anyway." "Yellow"
}

if (Test-Path -LiteralPath $core) { Say "A mod loader is already installed. Using it." }
else {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("dcoop_" + [Guid]::NewGuid().ToString("N"))
    try {
        Expand-Archive -LiteralPath $Loader -DestinationPath $tmp -Force
        $added = @()
        foreach ($f in Get-ChildItem -LiteralPath $tmp -Recurse -File -Force) {
            $rel = $f.FullName.Substring((Get-Item -LiteralPath $tmp).FullName.Length + 1)
            $to = Join-Path $game $rel
            if (Test-Path -LiteralPath $to) { Fail "$rel is already in the game folder and is not ours. Another mod loader? Nothing more was changed." }
            New-Item -ItemType Directory -Force (Split-Path -Parent $to) | Out-Null
            Copy-Item -LiteralPath $f.FullName -Destination $to
            $added += $rel
            Set-Content -LiteralPath $list -Value $added -Encoding UTF8
        }
    } finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force } }
    Say "Mod loader installed (BepInEx 5.4.23.6)."
}
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item -LiteralPath $Plugin -Destination (Join-Path $dest "DumpsterCoop.dll") -Force
if ($env:OS -eq "Windows_NT") { Get-ChildItem -LiteralPath $dest -File | Unblock-File }

Write-Host ""
Say "Installed. Start the game from Steam and press F8." "Green"
Say "Everyone who plays needs the same mod version and the same game version."
Done 0
