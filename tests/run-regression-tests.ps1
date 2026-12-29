param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot)
)
$ErrorActionPreference = "Stop"

$buildDir = Join-Path $RepoRoot "build"
$tmpDir   = Join-Path $RepoRoot "tests\_tmp"
Remove-Item $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

$pairExe = Join-Path $buildDir "MoonPair\Pair.exe"
$mbExe   = Join-Path $buildDir "MicBridge\MicBridge.exe"
$wdExe   = Join-Path $buildDir "EasyTierWatchdog\EasyTierWatchdog.exe"

$passed = 0; $failed = 0
function Assert-Case([string]$Name, [bool]$Condition, [string]$Detail) {
    if ($Condition) {
        $script:passed++
        Write-Host "[PASS] $Name — $Detail"
    } else {
        $script:failed++
        Write-Host "[FAIL] $Name — $Detail"
    }
}

function Invoke-Captured([string]$Exe, [string[]]$ArgList) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $out = & $Exe @ArgList 2>&1 | ForEach-Object { $_.ToString() }
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prev
    }
    return @{ Code = $code; Output = ($out -join "`n") }
}

Write-Host "=== 1. Independent Build ==="
& powershell.exe -ExecutionPolicy Bypass -File "$RepoRoot\scripts\build-all.ps1" -OutDir $buildDir
Assert-Case "IndependentBuild" ((Test-Path $pairExe) -and (Test-Path $mbExe) -and (Test-Path $wdExe)) "All 3 EXEs built cleanly"

Write-Host "`n=== 2. Fail-Closed Missing Config Tests (Non-Destructive) ==="
$r1 = Invoke-Captured $pairExe @("check")
Assert-Case "MoonPair_MissingConfig_FailClosed" ($r1.Code -ne 0 -and $r1.Output -match "Missing configuration") "exit=$($r1.Code)"

$rDisc = Invoke-Captured $pairExe @("discover")
Assert-Case "MoonPair_Discover_ReadOnly" ($rDisc.Code -eq 0 -and $rDisc.Output -match "DISPLAY") "exit=$($rDisc.Code)"

$r2 = Invoke-Captured $mbExe @("--selftest")
Assert-Case "MicBridge_MissingConfig_FailClosed" ($r2.Code -ne 0 -and $r2.Output -match "Missing configuration") "exit=$($r2.Code)"

$r3 = Invoke-Captured $wdExe @("--test-mode", "--duration", "3", "--state-dir", "$tmpDir\wd-nocfg")
Assert-Case "Watchdog_MissingConfig_FailClosed" ($r3.Code -ne 0 -and $r3.Output -match "Missing configuration") "exit=$($r3.Code)"

Write-Host "`n=== 3. Placeholder Config Refusal & Stale Session GUID Isolation ==="
Copy-Item "$RepoRoot\config.templates\moonpair.template.json" "$buildDir\MoonPair\moonpair.config.json" -Force
$r4 = Invoke-Captured $pairExe @("check")
Assert-Case "MoonPair_PlaceholderConfig_Refused" ($r4.Code -ne 0 -and $r4.Output -match "Incomplete display|placeholder") "exit=$($r4.Code)"

# Non-destructive stale-session GUID isolation check (no lease file -> does not touch displays)
@'
{
  "display": {
    "internalPanelPrefix": "\\\\?\\DISPLAY#DUMMY1#",
    "internalWidth": 1920,
    "internalHeight": 1080,
    "internalHz": 60,
    "internalScalePct": 100,
    "internalRefreshNum": 60,
    "internalRefreshDen": 1,
    "virtualDisplayPrefix": "\\\\?\\DISPLAY#DUMMY2#",
    "virtualDisplayName": "VirtualDisplay",
    "virtualWidth": 1920,
    "virtualHeight": 1080,
    "virtualHz": 60,
    "virtualScalePct": 100
  },
  "sunshine": {
    "logPath": "nonexistent.log",
    "processName": "sunshine",
    "streamUdpPort": 47998
  },
  "audio": {
    "enabled": false,
    "physicalMicPattern": "DummyMic",
    "virtualMicPattern": "Sunshine Virtual Microphone",
    "bridgeDevicePattern": "VB-Audio Virtual Cable",
    "micBridgeExePath": ""
  }
}
'@ | Set-Content "$buildDir\MoonPair\moonpair.config.json" -Encoding UTF8
"extend|12345|0|NEW-SESSION-GUID" | Set-Content "$buildDir\MoonPair\request" -NoNewline -Encoding UTF8
Invoke-Captured $pairExe @("end", "OLD-SESSION-GUID") | Out-Null
$reqAfterStale = Get-Content "$buildDir\MoonPair\request" -Raw
Assert-Case "MoonPair_StaleSessionEnd_Ignored" ($reqAfterStale -eq "extend|12345|0|NEW-SESSION-GUID") "request preserved"
Invoke-Captured $pairExe @("end", "NEW-SESSION-GUID") | Out-Null
Assert-Case "MoonPair_MatchingSessionEnd_Accepted" (-not (Test-Path "$buildDir\MoonPair\request")) "request cleared"
Remove-Item "$buildDir\MoonPair\moonpair.config.json", "$buildDir\MoonPair\pair.log" -Force -ErrorAction SilentlyContinue

# Non-admin installer refusal check (only meaningful when running non-elevated)
$isAdmin = (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $rAdm = Invoke-Captured "powershell.exe" @("-ExecutionPolicy", "Bypass", "-File", "$RepoRoot\scripts\easytier\Install-EasyTier-Task.ps1", "-SourceDir", "$tmpDir")
    Assert-Case "Installer_NonAdmin_FailClosed" ($rAdm.Code -eq 5 -and $rAdm.Output -match "Administrator privileges") "exit=$($rAdm.Code)"
}

Write-Host "`n=== 4. Watchdog Isolated Functional Tests (With Temp Config) ==="
$wdCfg = "$buildDir\EasyTierWatchdog\watchdog.config.json"
Copy-Item "$RepoRoot\config.templates\watchdog.template.json" $wdCfg -Force

# 4a. Duplicate Mutex
$p1 = Start-Process -FilePath $wdExe -ArgumentList @("--test-mode", "--duration", "8", "--poll", "2", "--state-dir", "$tmpDir\wd-mutex") -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 2
$rDup = Invoke-Captured $wdExe @("--test-mode", "--duration", "4", "--state-dir", "$tmpDir\wd-mutex")
$p1.WaitForExit(10000) | Out-Null
Assert-Case "Watchdog_DuplicateMutex_Blocked" ($rDup.Output -match "already running") "$($rDup.Output)"

# 4b. Invalid override NIC (no silent fallback)
Invoke-Captured $wdExe @("--test-mode", "--duration", "3", "--poll", "2", "--override", "NONEXISTENT_NIC", "--state-dir", "$tmpDir\wd-nonet") | Out-Null
$stNoNet = Get-Content "$tmpDir\wd-nonet\watchdog-status.json" -Raw
Assert-Case "Watchdog_InvalidNIC_NoSilentFallback" ($stNoNet -match '"state": "NO_PHYSICAL_NIC"') "state=NO_PHYSICAL_NIC"

# 4c. Abnormal child exit + backoff recovery
Invoke-Captured $wdExe @("--test-mode", "--duration", "10", "--poll", "2", "--state-dir", "$tmpDir\wd-crash", "--mock-child", "cmd.exe", "--mock-args", "/c exit 1") | Out-Null
$crashLog = Get-Content "$tmpDir\wd-crash\watchdog.log" -Raw
Assert-Case "Watchdog_AbnormalExit_Recovery" ($crashLog -match "MOCK_INITIAL_START" -and $crashLog -match "MOCK_PROCESS_EXITED") "initial + recovery logged"

# 4d. User stop flag & resume
New-Item -ItemType Directory -Force -Path "$tmpDir\wd-stop" | Out-Null
"stopped" | Set-Content "$tmpDir\wd-stop\stopped-by-user.flag" -Encoding UTF8
$pStop = Start-Process -FilePath $wdExe -ArgumentList @("--test-mode", "--duration", "8", "--poll", "2", "--state-dir", "$tmpDir\wd-stop", "--mock-child", "cmd.exe", "--mock-args", "/c exit 0") -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 3
$stStop = Get-Content "$tmpDir\wd-stop\watchdog-status.json" -Raw
Remove-Item "$tmpDir\wd-stop\stopped-by-user.flag" -Force
$pStop.WaitForExit(10000) | Out-Null
$resumeLog = Get-Content "$tmpDir\wd-stop\watchdog.log" -Raw
Assert-Case "Watchdog_ManualStop_And_Resume" ($stStop -match "STOPPED_BY_USER" -and $resumeLog -match "MOCK_INITIAL_START") "respected stop flag & resumed"

Remove-Item $wdCfg -Force -ErrorAction SilentlyContinue

Write-Host "`n=== 5. Privacy & Redaction Gate ==="
$rSan = Invoke-Captured "powershell.exe" @("-ExecutionPolicy", "Bypass", "-File", "$RepoRoot\scripts\sanitize-check.ps1", "-RepoRoot", "$RepoRoot")
Write-Host $rSan.Output
Assert-Case "SanitizeCheck_ZeroViolations" ($rSan.Code -eq 0) "exit=$($rSan.Code)"

Remove-Item $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "`n=== SUMMARY: PASSED=$passed FAILED=$failed ==="
if ($failed -gt 0) { exit 1 }
exit 0
