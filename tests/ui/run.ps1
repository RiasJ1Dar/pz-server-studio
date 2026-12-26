# Window tests: starts the built app with a throw-away profile and data folder, runs tests\ui\*.js in its page and reports.
#   pwsh tests\ui\run.ps1 [-Only status,servers] [-Exe <PzServerConfig.exe>] [-Out <folder>] [-Show]
# The user's settings and game profile are not touched, and the windows stay off the screen (-Show puts them on it).
# At most -Parallel windows at once, and a new one only while memory is left: ten at once beside a running game used it all up.
# Pictures and results are left in <Out>\<test>; the exit code is the number of failed tests.
param([string[]]$Only, [string]$Exe, [string]$Out, [int]$Seconds = 170, [int]$Parallel = 3, [switch]$Show)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$root = Split-Path (Split-Path $PSScriptRoot)
if (-not $Exe) { $Exe = Join-Path $root 'src\PzCfg.App\bin\Release\net10.0-windows\PzServerConfig.exe' }
if (-not (Test-Path $Exe)) { throw "No app at $Exe. Build it first: dotnet build src/PzCfg.App -c Release" }
if (-not $Out) { $Out = Join-Path ([IO.Path]::GetTempPath()) ('pzcfg-ui-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
# A folder used before holds the profile that run changed: take a new one next to it.
if (Test-Path $Out) { $Out = $Out.TrimEnd('\', '/') + '-' + (Get-Date -Format 'HHmmss') }
$lib = Get-Content (Join-Path $PSScriptRoot 'lib.js') -Raw
$tests = Get-ChildItem $PSScriptRoot -Filter *.js | Where-Object { $_.Name -ne 'lib.js' -and (-not $Only -or $_.BaseName -in $Only) }
if (-not $tests) { throw 'No such test' }

function FreeGB { (Get-CimInstance Win32_OperatingSystem).FreeVirtualMemory / 1MB }

# Each has its own profile, data folder and WebView2.
function Start-UiTest($t) {
    $dir = Join-Path $Out $t.BaseName
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'profile') $dir -Recurse -Force
    # What only one test needs in its profile lies in profile-<test>.
    $own = Join-Path $PSScriptRoot "profile-$($t.BaseName)"
    if (Test-Path $own) { Copy-Item (Join-Path $own '*') (Join-Path $dir 'profile') -Recurse -Force }
    # Only the test of the first start meets the app as a new user does.
    New-Item -ItemType Directory -Force (Join-Path $dir 'data') | Out-Null
    if ($t.BaseName -ne 'welcome') { '{"Welcomed":true}' | Set-Content (Join-Path $dir 'data\settings.json') -Encoding utf8NoBOM }
    # What only one test needs running beside it lies in <test>.game.ps1 (a stand-in for the game).
    $side = Join-Path $PSScriptRoot "$($t.BaseName).game.ps1"
    $game = if (Test-Path $side) { & $side -Dir $dir -Prepare; Start-ThreadJob -FilePath $side -ArgumentList $dir }
    $js = Join-Path $dir 'test.js'
    ($lib + "`n" + (Get-Content $t.FullName -Raw)).Replace('__DIR__', (ConvertTo-Json $dir)) | Set-Content $js -Encoding utf8NoBOM
    $psi = [Diagnostics.ProcessStartInfo]::new($Exe)
    $psi.UseShellExecute = $false
    foreach ($a in '--profile', (Join-Path $dir 'profile'), '--lang', 'uk') { $psi.ArgumentList.Add($a) }
    $psi.Environment['PZCFG_UITEST'] = $js
    $psi.Environment['PZCFG_UITEST_SECONDS'] = "$Seconds"
    $psi.Environment['PZCFG_UITEST_HIDDEN'] = $Show ? '0' : '1'
    $psi.Environment['PZCFG_NO_UPDATE_CHECK'] = '1'
    $psi.Environment['PZCFG_DATA'] = Join-Path $dir 'data'
    $psi.Environment['PZCFG_WORLDED_WORK'] = Join-Path $dir 'work'
    [pscustomobject]@{ Name = $t.BaseName; Dir = $dir; Result = "$js.result.json"; Game = $game; Process = [Diagnostics.Process]::Start($psi); Clock = [Diagnostics.Stopwatch]::StartNew() }
}

function Complete-UiTest($r) {
    if (-not $r.Process.HasExited) { $r.Process.Kill($true) }
    if ($r.Game) { Stop-Job $r.Game; Receive-Job $r.Game 2>&1 | ForEach-Object { "        (game) $_" }; Remove-Job $r.Game }
    # The LiveMap service outlives the app by design; not a test's own one.
    Get-Process livemap-server -ErrorAction Ignore | Where-Object { $_.Path -and $_.Path.StartsWith((Resolve-Path $r.Dir).Path, 'OrdinalIgnoreCase') } | Stop-Process -Force
    $res = if (Test-Path $r.Result) { Get-Content $r.Result -Raw | ConvertFrom-Json }
    if ($res -is [string]) { $res = $res | ConvertFrom-Json }
    $bad = @($res.checks | Where-Object { -not $_.ok })
    $ok = $res -and $res.checks.Count -and -not $bad.Count -and -not $res.errors.Count
    if (-not $ok) { $script:failed++ }
    '{0}  {1}: {2} checks' -f ($ok ? 'ok    ' : 'FAILED'), $r.Name, @($res.checks).Count
    foreach ($b in $bad) { "        - $($b.name): $($b.seen)" }
    foreach ($e in $res.errors) { "        ! $e" }
    if (-not $res) { '        ! no result in time' }
}

$failed = 0
$queue = [Collections.Generic.Queue[object]]::new([object[]]@($tests))
$running = [Collections.Generic.List[object]]::new()
$waited = [Diagnostics.Stopwatch]::StartNew()
try {
    while ($queue.Count -or $running.Count) {
        foreach ($r in @($running | Where-Object { $_.Process.HasExited -or $_.Clock.Elapsed.TotalSeconds -gt $Seconds + 30 })) {
            [void]$running.Remove($r)
            Complete-UiTest $r
        }
        if ($queue.Count -and $running.Count -lt $Parallel) {
            # A window takes its memory in the first seconds, so one is started at a time.
            if ((FreeGB) -ge 5) { $running.Add((Start-UiTest $queue.Dequeue())); $waited.Restart(); Start-Sleep 4; continue }
            if (-not $running.Count -and $waited.Elapsed.TotalSeconds -gt 60) { throw ('Only {0:n1} GB of memory left: close something and run {1} again' -f (FreeGB), ($queue.BaseName -join ',')) }
        }
        Start-Sleep -Milliseconds 500
    }
}
finally { foreach ($r in $running) { if (-not $r.Process.HasExited) { $r.Process.Kill($true) } } }
"Pictures and results: $Out"
exit $failed
