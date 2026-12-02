# ISO-002: cold/warm start benchmark for LuaTools.exe.
#
# Measures wall time from process start until the main window handle exists
# (first interactive frame — the honest, scriptable proxy for "app is up").
# Mirrors GuiE2ETests' isolation: fresh LUATOOLS_DATA_DIR per run (cold) or a
# shared one (warm), onboarding pre-completed, bridge + single-instance off.
#
# Usage:
#   .\scripts\bench-coldstart.ps1 [-Exe <path>] [-Runs 5] [-Mode cold|warm|both]
#
# Release build strongly recommended (Debug JIT differs by ~2-3x). Record the
# machine context next to the numbers per METRICS.md.
param(
    [string]$Exe = "",
    [int]$Runs = 5,
    [ValidateSet('cold','warm','both')][string]$Mode = 'both',
    [int]$TimeoutSec = 60
)

$ErrorActionPreference = 'Stop'

if (-not $Exe) {
    $Exe = Join-Path $PSScriptRoot '..\src\LuaTools.Presentation.Wpf\bin\Release\net8.0-windows\LuaTools.exe'
    $Exe = [IO.Path]::GetFullPath($Exe)
}
if (-not (Test-Path $Exe)) { throw "Exe not found: $Exe (build Release first, or pass -Exe)" }

function Measure-Start([string]$dataDir) {
    $psi = @{
        FilePath         = $Exe
        PassThru         = $true
        WorkingDirectory = $env:TEMP
    }
    # ProcessStartInfo via Start-Process can't set env vars directly on PS5 —
    # use System.Diagnostics.Process for full env control (same as the tests).
    $si = [System.Diagnostics.ProcessStartInfo]::new()
    $si.FileName = $Exe
    $si.WorkingDirectory = $env:TEMP
    $si.UseShellExecute = $false
    $si.Environment['LUATOOLS_DATA_DIR'] = $dataDir
    $si.Environment['LUATOOLS_SINGLE_INSTANCE'] = '0'
    $si.Environment['LUATOOLS_DISABLE_BRIDGE'] = '1'

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $p = [System.Diagnostics.Process]::Start($si)
    try {
        while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
            $p.Refresh()
            if ($p.HasExited) { throw "process exited early (code $($p.ExitCode))" }
            if ($p.MainWindowHandle -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 50
        }
        $sw.Stop()
        if ($p.MainWindowHandle -eq [IntPtr]::Zero) { throw "no main window within ${TimeoutSec}s" }
        return [math]::Round($sw.Elapsed.TotalMilliseconds)
    } finally {
        try { $p.CloseMainWindow() | Out-Null; $p.WaitForExit(5000) | Out-Null } catch {}
        if (-not $p.HasExited) { try { $p.Kill() } catch {} }
        $p.Dispose()
    }
}

function Invoke-Bench([string]$label, [bool]$freshEachRun) {
    $base = Join-Path $env:TEMP ("luatools-bench-" + [guid]::NewGuid().ToString('N'))
    $shared = Join-Path $base 'profile'
    New-Item -ItemType Directory -Force $shared | Out-Null
    # Pre-complete onboarding so first-run wizard doesn't skew the number.
    Set-Content (Join-Path $shared 'cache.json') '{"OnboardingComplete":true}' -NoNewline

    $times = @()
    try {
        for ($i = 1; $i -le $Runs; $i++) {
            $dir = if ($freshEachRun) {
                $d = Join-Path $base "run$i"
                New-Item -ItemType Directory -Force $d | Out-Null
                Copy-Item (Join-Path $shared 'cache.json') $d -Force
                $d
            } else { $shared }
            $ms = Measure-Start $dir
            $times += $ms
            Write-Host ("BENCH {0,-5} run{1}/{2}: {3} ms" -f $label, $i, $Runs, $ms)
        }
    } finally {
        Remove-Item $base -Recurse -Force -ErrorAction SilentlyContinue
    }

    $sorted = $times | Sort-Object
    $median = if ($sorted.Count % 2) { $sorted[[int]($sorted.Count/2)] } else { [math]::Round(($sorted[$sorted.Count/2 - 1] + $sorted[$sorted.Count/2]) / 2) }
    Write-Host ("BENCH {0,-5} median: {1} ms  (min {2}, max {3}, n={4})" -f $label, $median, $sorted[0], $sorted[-1], $times.Count)
}

if ($Mode -in 'cold','both') { Invoke-Bench 'cold' $true }
if ($Mode -in 'warm','both') { Invoke-Bench 'warm' $false }
