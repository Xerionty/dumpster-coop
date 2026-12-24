# Test lab runner. Starts and stops the test copies in lab\ and nothing else.
#
# Jobs are files: lab\runner\in\<name>.job with one line:
#   start <copy> | stop <copy> | stop all | exit      copies: host, guest, guest2, guest3
# State is written to lab\runner\out\status.txt every second.
# While it runs, it asks Windows not to go to sleep. That ends when this window closes.
param([double]$MaxHours = 12)
$ErrorActionPreference = "Stop"
$Repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$Lab  = Join-Path $Repo "lab"
$In   = Join-Path $Lab "runner\in"
$Out  = Join-Path $Lab "runner\out"
$Copies = "host", "guest", "guest2", "guest3"
$Company = @{ host = "DDSCoopLab__A"; guest = "DDSCoopLab__B"; guest2 = "DDSCoopLab__C"; guest3 = "DDSCoopLab__D" }
# Files each copy owns. Everything else in the guest copies is a hard link to the host copy.
$Private = '^(BepInEx\\|coop-|Player\.log|steam_appid\.txt|winhttp\.dll|doorstop_config\.ini|\.doorstop_version|DDS_Data\\(globalgamemanagers|boot\.config|app\.info)$)'
$Running = @{}

New-Item -ItemType Directory -Force $In, $Out | Out-Null
Get-ChildItem $In -File | Remove-Item -Force
$LogFile = Join-Path $Out "runner.log"
Set-Content $LogFile "started $(Get-Date -Format s)" -Encoding ASCII
function Log($m) { $l = "$(Get-Date -Format HH:mm:ss) $m"; Write-Host $l; Add-Content $LogFile $l -Encoding ASCII }

function Build-Guest($who) {
    $h = Join-Path $Lab "host"; $g = Join-Path $Lab $who; $n = 0
    foreach ($f in Get-ChildItem $h -Recurse -File) {
        $rel = $f.FullName.Substring($h.Length + 1)
        if ($rel -match $Private) { continue }
        $to = Join-Path $g $rel
        if (Test-Path -LiteralPath $to) { continue }
        New-Item -ItemType Directory -Force (Split-Path -Parent $to) | Out-Null
        New-Item -ItemType HardLink -Path $to -Target $f.FullName | Out-Null
        $n++
    }
    Log "$who copy ready, $n new links"
}

# A copy may only start if its own save location was changed, so it can never reach the real saves.
function Test-Isolated($who) {
    $f = Join-Path $Lab "$who\DDS_Data\globalgamemanagers"
    $s = [IO.File]::Open($f, "Open", "Read", "ReadWrite")
    try { $b = New-Object byte[] 4096; [void]$s.Read($b, 0, 4096) } finally { $s.Dispose() }
    $t = [Text.Encoding]::ASCII.GetString($b)
    return $t.Contains($Company[$who]) -and -not $t.Contains("Big Play Pera") -and
        ((Get-Content (Join-Path $Lab "$who\steam_appid.txt") -Raw).Trim() -eq "480") -and
        (Test-Path (Join-Path $Lab "$who\coop-lab.flag"))
}

function Alive($who) { return $Running[$who] -and -not $Running[$who].HasExited }

function Start-Copy($who) {
    if (Alive $who) { Log "$who is already running"; return }
    if (-not (Test-Isolated $who)) { Log "REFUSED: $who is not isolated"; return }
    $dir = Join-Path $Lab $who
    $a = "-screen-fullscreen 0 -screen-width 960 -screen-height 540 -logFile `"$dir\Player.log`""
    $Running[$who] = Start-Process (Join-Path $dir "DDS.exe") -ArgumentList $a -WorkingDirectory $dir -PassThru
    Log "started $who, pid $($Running[$who].Id)"
}

function Stop-Copy($who) {
    if (-not (Alive $who)) { Log "$who is not running"; return }
    $Running[$who].Kill(); [void]$Running[$who].WaitForExit(10000)
    Log "stopped $who"
}

function Write-Status {
    $l = @("time=$(Get-Date -Format s)")
    foreach ($w in $Copies) {
        $p = $Running[$w]
        if (-not $p) { $l += "$w=never started" }
        elseif ($p.HasExited) { $l += "$w=exited code $($p.ExitCode)" }
        else { $p.Refresh(); $l += "$w=running pid $($p.Id) responding $($p.Responding) memory $([int]($p.WorkingSet64/1MB)) MB" }
    }
    $l += "realSaveFolderExists=$(Test-Path "$env:USERPROFILE\AppData\LocalLow\Big Play Pera")"
    $l += "realPrefsExist=$(Test-Path 'HKCU:\Software\Big Play Pera')"
    $l += "steamRunning=$([bool](Get-Process steam -ErrorAction SilentlyContinue))"
    $l += "freeMemory=$([int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1024)) MB"
    Set-Content (Join-Path $Out "status.txt") $l -Encoding ASCII
}

$env:SteamAppId = "480"; $env:SteamGameId = "480"
$power = Add-Type -Name P -Namespace W -PassThru -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint f);'
[void]$power::SetThreadExecutionState([uint32]2147483649)
$end = (Get-Date).AddHours($MaxHours)
try {
    foreach ($w in "guest", "guest2", "guest3") { Build-Guest $w }
    Log "waiting for jobs. Closing this window ends the lab."
    :main while ((Get-Date) -lt $end) {
        foreach ($f in Get-ChildItem $In -Filter *.job | Sort-Object Name) {
            try { $job = (Get-Content $f.FullName -Raw).Trim(); Remove-Item $f.FullName -Force } catch { continue }
            try {
                $verb, $who = $job -split " ", 2
                if ($job -eq "exit") { break main }
                elseif ($job -eq "stop all") { foreach ($w in $Copies) { if (Alive $w) { Stop-Copy $w } } }
                elseif ($verb -ceq "start" -and $Copies -ccontains $who) { Start-Copy $who }
                elseif ($verb -ceq "stop" -and $Copies -ccontains $who) { Stop-Copy $who }
                else { Log "unknown job ignored" }
            } catch { Log "job failed: $($_.Exception.Message)" }
        }
        try { Write-Status } catch { Log "status: $($_.Exception.Message)" }
        Start-Sleep -Milliseconds 1000
    }
} catch { Log "runner error: $($_.Exception.Message)"; throw }
finally {
    foreach ($w in $Copies) { if (Alive $w) { Stop-Copy $w } }
    [void]$power::SetThreadExecutionState([uint32]2147483648)
    Log "ended"
}
