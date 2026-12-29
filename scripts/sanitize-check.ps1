param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$ExtraPatternsFile = ""
)

$ErrorActionPreference = "Stop"

# Generic structural privacy/secret patterns (zero personal strings embedded in repo)
$forbiddenPatterns = [ordered]@{
    "User_Profile_Path"   = 'C:\\Users\\(?!<|Public|Default|All Users)[A-Za-z0-9._-]+'
    "Non_System_Drive"    = '(?<![A-Za-z])[D-Z]:\\(?!<)[A-Za-z0-9._-]+'
    "Real_NetworkSecret"  = 'network_secret\s*=\s*"[^<"]+'
    "Private_SSH_Key"     = 'BEGIN (OPENSSH|RSA|EC|DSA) PRIVATE KEY'
    "Private_LAN_IP"      = '\b192\.168\.\d{1,3}\.\d{1,3}\b'
    "Tailscale_CGNAT_IP"  = '\b100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.\d{1,3}\.\d{1,3}\b'
}

if (-not [string]::IsNullOrWhiteSpace($ExtraPatternsFile) -and (Test-Path -LiteralPath $ExtraPatternsFile -PathType Leaf)) {
    $idx = 0
    foreach ($line in (Get-Content -LiteralPath $ExtraPatternsFile)) {
        $t = $line.Trim()
        if ([string]::IsNullOrWhiteSpace($t) -or $t.StartsWith("#")) { continue }
        $idx++
        $forbiddenPatterns["Extra_$idx"] = $t
    }
}

$forbiddenExtensions = @('.exe', '.dll', '.sys', '.pdb', '.png', '.jpg', '.jpeg', '.key', '.pem', '.log', '.reg')

$files = Get-ChildItem -Path $RepoRoot -Recurse -File | Where-Object {
    $_.FullName -notmatch '\\\.git\\' -and $_.FullName -notmatch '\\build\\' -and $_.FullName -notmatch '\\tests\\_tmp\\'
}

$violations = @()

foreach ($f in $files) {
    $rel = $f.FullName.Substring($RepoRoot.Length).TrimStart('\')
    if ($f.Extension.ToLower() -in $forbiddenExtensions) {
        $violations += "[FORBIDDEN_EXT] $rel ($($f.Extension))"
        continue
    }
    if ($f.Name -eq "sanitize-check.ps1") { continue }
    foreach ($pName in $forbiddenPatterns.Keys) {
        $hits = @(Select-String -LiteralPath $f.FullName -Pattern $forbiddenPatterns[$pName] -ErrorAction SilentlyContinue)
        if ($hits.Count -gt 0) {
            $violations += "[PATTERN:$pName] $rel (matches=$($hits.Count))"
        }
    }
}

Write-Host "Scanned $($files.Count) repository files under $RepoRoot"
if ($violations.Count -gt 0) {
    Write-Host "SANITIZE CHECK FAILED ($($violations.Count) violations):"
    $violations | ForEach-Object { Write-Host "  $_" }
    exit 1
}

Write-Host "SANITIZE CHECK PASSED: 0 privacy/secret/binary violations."
exit 0
