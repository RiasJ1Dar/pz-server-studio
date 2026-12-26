<#
.SYNOPSIS
  Tests and builds the two single-file executables, then signs them.

.DESCRIPTION
  dist\PzServerConfig.exe               needs the .NET 10 Desktop Runtime (small)
  dist\PzServerConfig-selfcontained.exe carries .NET inside (large, runs anywhere on Windows 10/11 x64)

  Signing uses a code-signing certificate from Cert:\CurrentUser\My:
  -Thumbprint picks one; without it the first valid code-signing certificate is used.
  -NoSign skips signing. No certificate means the files stay unsigned (with a warning).

.EXAMPLE
  pwsh build\build.ps1
  pwsh build\build.ps1 -Thumbprint 94F8... -SkipTests
#>
param(
    [string]$Thumbprint,
    [switch]$NoSign,
    [switch]$SkipTests,
    [string]$TimestampServer = 'http://timestamp.digicert.com',
    # PzWorldEditor.exe built from the editor's tag named in build\worlded.json (build_exe\build.cmd in that checkout)
    [string]$WorldEditorExe,
    # livemap-server.exe of the version pinned in build\livemap.json (dist\embed of LiveMap)
    [string]$LiveMapExe
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$app = Join-Path $root 'src\PzCfg.App\PzCfg.App.csproj'

# The world editor that goes inside the app: the exe pinned in build\worlded.json, checked by its SHA-256.
# From 0.5.2 the editor has no release of its own: build it from the pinned tag and pass -WorldEditorExe once
# (it is kept in artifacts\worlded). Older pins name a release download in "url".
$pin = Get-Content (Join-Path $PSScriptRoot 'worlded.json') -Raw | ConvertFrom-Json
$wed = Join-Path $root 'artifacts\worlded\PzWorldEditor.exe'
$hash = { param($f) (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant() }
if (-not (Test-Path $wed) -or (& $hash $wed) -ne $pin.sha256) {
    New-Item -ItemType Directory (Split-Path $wed) -Force | Out-Null
    if ($WorldEditorExe) { Copy-Item $WorldEditorExe $wed -Force }
    elseif ($pin.url) { Invoke-WebRequest $pin.url -OutFile $wed }
    else { throw "Build PzWorldEditor.exe $($pin.version) from $($pin.repo) tag $($pin.tag) (build_exe\build.cmd) and pass -WorldEditorExe <path>" }
    if ((& $hash $wed) -ne $pin.sha256) {
        Remove-Item $wed
        throw "PzWorldEditor.exe $($pin.version) does not match the SHA-256 in build\worlded.json"
    }
}

$cert = if ($NoSign) { $null }
        elseif ($Thumbprint) { Get-Item "Cert:\CurrentUser\My\$Thumbprint" }
        else { Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.NotAfter -gt (Get-Date) } | Select-Object -First 1 }
$sign = { param($f)
    $r = Set-AuthenticodeSignature -FilePath $f -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampServer
    if ($r.Status -ne 'Valid') { throw "Signing $(Split-Path $f -Leaf) failed: $($r.StatusMessage)" }
}

# The LiveMap service inside the app: the pinned exe, checked by its SHA-256, then signed like the app itself (an antivirus takes
# unsigned programs away). Signing changes the file, so what goes in is the signed one with its own SHA-256 in livemap.json.
$lm = Get-Content (Join-Path $PSScriptRoot 'livemap.json') -Raw | ConvertFrom-Json
$lmExe = Join-Path $root 'artifacts\livemap\livemap-server.exe'
$lmDir = Join-Path $root 'artifacts\livemap\embed'
if ($LiveMapExe) { New-Item -ItemType Directory (Split-Path $lmExe) -Force | Out-Null; Copy-Item $LiveMapExe $lmExe -Force }
if (-not (Test-Path $lmExe)) { throw "Pass -LiveMapExe <livemap-server.exe $($lm.version)>: the version in build\livemap.json" }
if ((& $hash $lmExe) -ne $lm.sha256) { throw "livemap-server.exe does not match the SHA-256 of $($lm.version) in build\livemap.json" }
$kept = if (Test-Path "$lmDir\livemap.json") { Get-Content "$lmDir\livemap.json" -Raw | ConvertFrom-Json }
$signer = if ($cert) { $cert.Thumbprint } else { '' }
if (-not $kept -or $kept.from -ne $lm.sha256 -or $kept.signer -ne $signer -or -not (Test-Path "$lmDir\livemap-server.exe") -or (& $hash "$lmDir\livemap-server.exe") -ne $kept.sha256) {
    New-Item -ItemType Directory $lmDir -Force | Out-Null
    Copy-Item $lmExe "$lmDir\livemap-server.exe" -Force
    if ($cert) { & $sign "$lmDir\livemap-server.exe" }
    [ordered]@{ version = $lm.version; sha256 = (& $hash "$lmDir\livemap-server.exe"); from = $lm.sha256; signer = $signer } |
        ConvertTo-Json | Set-Content "$lmDir\livemap.json" -Encoding utf8NoBOM
}

if (-not $SkipTests) {
    dotnet test --project (Join-Path $root 'tests\PzCfg.Tests') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null
$obj = Join-Path $root 'artifacts'

$common = @('-c', 'Release', '-r', 'win-x64', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:DebugType=none', '-p:GenerateDocumentationFile=false')

dotnet publish $app @common '-p:SelfContained=false' -o (Join-Path $obj 'fx')
if ($LASTEXITCODE -ne 0) { throw 'publish (framework-dependent) failed' }
dotnet publish $app @common '-p:SelfContained=true' '-p:EnableCompressionInSingleFile=true' -o (Join-Path $obj 'sc')
if ($LASTEXITCODE -ne 0) { throw 'publish (self-contained) failed' }

Copy-Item (Join-Path $obj 'fx\PzServerConfig.exe') (Join-Path $dist 'PzServerConfig.exe')
Copy-Item (Join-Path $obj 'sc\PzServerConfig.exe') (Join-Path $dist 'PzServerConfig-selfcontained.exe')

$exes = Get-ChildItem $dist -Filter *.exe
if (-not $NoSign) {
    if (-not $cert) {
        Write-Warning 'No code-signing certificate found: the executables are NOT signed.'
    } else {
        foreach ($f in $exes) { & $sign $f.FullName }
    }
}

$sums = foreach ($f in $exes) {
    $h = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $($f.Name)"
}
$sums | Set-Content (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
foreach ($f in $exes) {
    $s = Get-AuthenticodeSignature $f.FullName
    '{0,-36} {1,8:N1} MB  {2}  {3}' -f $f.Name, ($f.Length / 1MB), $s.Status, $s.SignerCertificate.Subject
}
