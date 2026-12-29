param(
    [string]$InstallDir = "C:\Program Files\MoonPair\EasyTier",
    [string]$TaskName = "MoonPair_EasyTier_Watchdog",
    [switch]$KeepLogs
)
$ErrorActionPreference = "Stop"

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    [Console]::Error.WriteLine("[Uninstall] ERROR: Administrator privileges are required.")
    exit 5
}

Write-Host "=== Step 1: Stop & Unregister Scheduled Task ==="
$task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
if ($null -ne $task) {
    Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
    Write-Host "  Removed scheduled task: $TaskName"
} else {
    Write-Host "  Scheduled task not present: $TaskName"
}

Write-Host "=== Step 2: Stop Processes Running From InstallDir ==="
$normDir = $InstallDir.TrimEnd('\') + '\'
Get-Process -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        if ($_.Path -and $_.Path.StartsWith($normDir, [StringComparison]::OrdinalIgnoreCase)) {
            Write-Host "  Stopping PID $($_.Id) ($($_.ProcessName))"
            Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
        }
    } catch {}
}
Start-Sleep -Seconds 1

Write-Host "=== Step 3: Remove Protected InstallDir ==="
if (Test-Path -LiteralPath $InstallDir) {
    if ($KeepLogs) {
        Get-ChildItem -LiteralPath $InstallDir -Force | Where-Object { $_.Name -ne "logs" } | Remove-Item -Recurse -Force
        Write-Host "  Removed binaries/configs from $InstallDir (logs preserved)."
    } else {
        Remove-Item -LiteralPath $InstallDir -Recurse -Force
        Write-Host "  Removed $InstallDir completely."
    }
}
Write-Host "[Uninstall] Complete."
