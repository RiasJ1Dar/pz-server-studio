# Window tests: starts the built app with a throw-away profile and data folder, runs tests\ui\*.js in its page and reports.
#   pwsh tests\ui\run.ps1 [-Only status,servers] [-Exe <PzServerConfig.exe>] [-Out <folder>] [-Show]
# The user's settings and game profile are not touched, and the windows stay off the screen (-Show puts them on it).
# Pictures and results are left in <Out>\<test>; the exit code is the number of failed tests.
param([string[]]$Only, [string]$Exe, [string]$Out, [int]$Seconds = 170, [switch]$Show)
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

# All at once: each has its own profile, data folder and WebView2.
$runs = foreach ($t in $tests) {
    $dir = Join-Path $Out $t.BaseName
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'profile') $dir -Recurse -Force
    # What only one test needs in its profile lies in profile-<test>.
    $own = Join-Path $PSScriptRoot "profile-$($t.BaseName)"
    if (Test-Path $own) { Copy-Item (Join-Path $own '*') (Join-Path $dir 'profile') -Recurse -Force }
    # Only the test of the first start meets the app as a new user does.
    New-Item -ItemType Directory -Force (Join-Path $dir 'data') | Out-Null
    if ($t.BaseName -ne 'welcome') { '{"Welcomed":true}' | Set-Content (Join-Path $dir 'data\settings.json') -Encoding utf8NoBOM }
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
    [pscustomobject]@{ Name = $t.BaseName; Dir = $dir; Result = "$js.result.json"; Process = [Diagnostics.Process]::Start($psi); Clock = [Diagnostics.Stopwatch]::StartNew() }
}
$failed = 0
foreach ($r in $runs) {
    $left = ($Seconds + 30) * 1000 - $r.Clock.ElapsedMilliseconds
    if (-not $r.Process.WaitForExit([int][Math]::Max(1, $left))) { $r.Process.Kill($true) }
    $res = if (Test-Path $r.Result) { Get-Content $r.Result -Raw | ConvertFrom-Json }
    if ($res -is [string]) { $res = $res | ConvertFrom-Json }
    $bad = @($res.checks | Where-Object { -not $_.ok })
    $ok = $res -and $res.checks.Count -and -not $bad.Count -and -not $res.errors.Count
    if (-not $ok) { $failed++ }
    '{0}  {1}: {2} checks' -f ($ok ? 'ok    ' : 'FAILED'), $r.Name, @($res.checks).Count
    foreach ($b in $bad) { "        - $($b.name): $($b.seen)" }
    foreach ($e in $res.errors) { "        ! $e" }
    if (-not $res) { '        ! no result in time' }
}
"Pictures and results: $Out"
exit $failed
