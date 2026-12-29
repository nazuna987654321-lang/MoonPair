param(
    [string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "build")
)
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "Built-in .NET Framework 4.8 csc.exe not found at $csc" }

New-Item -ItemType Directory -Force -Path "$OutDir\MoonPair", "$OutDir\MicBridge", "$OutDir\EasyTierWatchdog" | Out-Null

Write-Host "=== Building MoonPair (Pair.exe) ==="
& $csc /nologo /optimize+ /target:exe `
    /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /out:"$OutDir\MoonPair\Pair.exe" `
    "$repoRoot\src\MoonPair\Config.cs" `
    "$repoRoot\src\MoonPair\Native.cs" `
    "$repoRoot\src\MoonPair\Follow.cs" `
    "$repoRoot\src\MoonPair\Mic.cs" `
    "$repoRoot\src\MoonPair\Guard.cs"
if ($LASTEXITCODE -ne 0) { throw "MoonPair build failed (exit=$LASTEXITCODE)" }

Write-Host "=== Building MicBridge (MicBridge.exe) ==="
& $csc /nologo /optimize+ /target:exe `
    /r:System.Web.Extensions.dll `
    /out:"$OutDir\MicBridge\MicBridge.exe" `
    "$repoRoot\src\MicBridge\MicBridge.cs"
if ($LASTEXITCODE -ne 0) { throw "MicBridge build failed (exit=$LASTEXITCODE)" }

Write-Host "=== Building EasyTierWatchdog (EasyTierWatchdog.exe) ==="
& $csc /nologo /optimize+ /target:exe `
    /r:System.Web.Extensions.dll `
    /out:"$OutDir\EasyTierWatchdog\EasyTierWatchdog.exe" `
    "$repoRoot\src\EasyTierWatchdog\EasyTierWatchdog.cs"
if ($LASTEXITCODE -ne 0) { throw "EasyTierWatchdog build failed (exit=$LASTEXITCODE)" }

Write-Host "`n=== Build Artifacts ==="
Get-ChildItem $OutDir -Recurse -Filter "*.exe" | ForEach-Object {
    $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    Write-Host "  $($_.Name) ($($_.Length) B) SHA256=$h"
}
