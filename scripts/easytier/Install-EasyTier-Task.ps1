param(
    [Parameter(Mandatory = $true)]
    [string]$SourceDir,
    [string]$InstallDir = "C:\Program Files\MoonPair\EasyTier",
    [string]$TaskName = "MoonPair_EasyTier_Watchdog",
    [string]$ChecksumsFile = ""
)
$ErrorActionPreference = "Stop"

# Fail-closed Administrator check
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    [Console]::Error.WriteLine("[Install] ERROR: Administrator privileges are required to register a SYSTEM scheduled task and harden Program Files ACLs.")
    exit 5
}

if (-not (Test-Path -LiteralPath $SourceDir -PathType Container)) {
    [Console]::Error.WriteLine("[Install] ERROR: SourceDir does not exist: $SourceDir")
    exit 2
}

if ([string]::IsNullOrWhiteSpace($ChecksumsFile)) {
    $ChecksumsFile = Join-Path $SourceDir "SHA256SUMS.txt"
}
if (-not (Test-Path -LiteralPath $ChecksumsFile -PathType Leaf)) {
    [Console]::Error.WriteLine("[Install] ERROR: Missing SHA256SUMS.txt manifest: $ChecksumsFile. Generate SHA-256 checksums for all runtime binaries and configs before deploying.")
    exit 2
}

# Abort if pre-existing installation or task exists (no silent overwrite)
if (Test-Path -LiteralPath $InstallDir) {
    [Console]::Error.WriteLine("[Install] ERROR: Refusing to overwrite existing InstallDir: $InstallDir. Run Uninstall-EasyTier-Task.ps1 first.")
    exit 3
}
$existingTask = $null
try {
    $existingTask = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
} catch {
    [Console]::Error.WriteLine("[Install] ERROR: Failed to query Scheduled Task '$TaskName': $($_.Exception.Message). Aborting safely.")
    exit 3
}
if ($null -ne $existingTask) {
    [Console]::Error.WriteLine("[Install] ERROR: Scheduled Task '$TaskName' already exists. Run Uninstall-EasyTier-Task.ps1 first.")
    exit 3
}

# Parse SHA256SUMS.txt (format: "<64-hex>  <relative-path>")
$manifest = @{}
foreach ($line in (Get-Content -LiteralPath $ChecksumsFile)) {
    $t = $line.Trim()
    if ([string]::IsNullOrWhiteSpace($t) -or $t.StartsWith("#")) { continue }
    if ($t -match '^([0-9A-Fa-f]{64})\s+\*?(.+)$') {
        $manifest[$Matches[2].Trim()] = $Matches[1].ToUpperInvariant()
    } else {
        Write-Error "[Install] Malformed checksum line: $t"
        exit 2
    }
}
if ($manifest.Count -eq 0) {
    Write-Error "[Install] SHA256SUMS.txt is empty."
    exit 2
}

function Verify-AclHardened([string]$TargetPath) {
    $acl = Get-Acl -LiteralPath $TargetPath
    foreach ($rule in $acl.Access) {
        $id = $rule.IdentityReference.Value
        if ($id -notmatch '^(NT AUTHORITY\\SYSTEM|BUILTIN\\Administrators)$') {
            throw "Unexpected ACL principal '$id' on $TargetPath"
        }
    }
}

function Harden-Path([string]$TargetPath) {
    if (Test-Path -LiteralPath $TargetPath -PathType Container) {
        & icacls $TargetPath /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' | Out-Null
    } else {
        & icacls $TargetPath /inheritance:r /grant:r 'SYSTEM:F' 'Administrators:F' | Out-Null
    }
    if ($LASTEXITCODE -ne 0) { throw "icacls failed (exit=$LASTEXITCODE) on $TargetPath" }
    Verify-AclHardened $TargetPath
}

$createdInstallDir = $false
try {
    Write-Host "=== Step 1: Create & Harden Destination Directory ==="
    New-Item -ItemType Directory -Force -Path $InstallDir, "$InstallDir\config", "$InstallDir\state", "$InstallDir\logs" | Out-Null
    $createdInstallDir = $true
    Harden-Path $InstallDir
    Harden-Path "$InstallDir\config"
    Harden-Path "$InstallDir\state"
    Harden-Path "$InstallDir\logs"

    Write-Host "=== Step 2: Copy & Verify SHA-256 Inside Protected Directory ==="
    foreach ($rel in $manifest.Keys) {
        $src = Join-Path $SourceDir $rel
        $dst = Join-Path $InstallDir $rel
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) {
            throw "Missing required source file: $src"
        }
        $dstParent = Split-Path -Parent $dst
        if (-not (Test-Path -LiteralPath $dstParent)) {
            New-Item -ItemType Directory -Force -Path $dstParent | Out-Null
            Harden-Path $dstParent
        }
        Copy-Item -LiteralPath $src -Destination $dst -Force
        Harden-Path $dst
        $actual = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash.ToUpperInvariant()
        if ($actual -ne $manifest[$rel]) {
            throw "Post-copy SHA-256 mismatch on $rel (expected=$($manifest[$rel]) actual=$actual)"
        }
        Write-Host "  [OK] $rel ($actual)"
    }

    Write-Host "=== Step 3: Register AtStartup SYSTEM Scheduled Task ==="
    $wdExe = Join-Path $InstallDir "EasyTierWatchdog.exe"
    if (-not (Test-Path -LiteralPath $wdExe -PathType Leaf)) {
        throw "EasyTierWatchdog.exe was not included in SHA256SUMS.txt manifest."
    }
    $action = New-ScheduledTaskAction -Execute $wdExe -WorkingDirectory $InstallDir
    $trigger = New-ScheduledTaskTrigger -AtStartup
    $principalTask = New-ScheduledTaskPrincipal -UserId "NT AUTHORITY\SYSTEM" -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet `
        -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -MultipleInstances IgnoreNew `
        -RestartCount 3 `
        -RestartInterval (New-TimeSpan -Minutes 1)

    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principalTask -Settings $settings | Out-Null
    Write-Host "[Install] Registered '$TaskName' cleanly (zero reboot). Start manually with: Start-ScheduledTask -TaskName '$TaskName'"
} catch {
    Write-Warning "[Install] Failed: $($_.Exception.Message). Rolling back..."
    try { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue } catch {}
    if ($createdInstallDir -and (Test-Path -LiteralPath $InstallDir)) {
        Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    exit 1
}
