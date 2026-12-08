$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$buildTmp = Join-Path $root "_build_tmp"
$distDir  = Join-Path $root "dist"

Write-Host "=== 1. Preparing _build_tmp and tw_overlay.zip ==="
if (Test-Path $buildTmp) { Remove-Item $buildTmp -Recurse -Force }
New-Item -ItemType Directory -Force -Path $buildTmp | Out-Null
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$overlayDir = Join-Path $root "overlay"
$overlayZip = Join-Path $buildTmp "tw_overlay.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($overlayDir, $overlayZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "=== 2. Building CapsWriterTW.App (Release) ==="
$appProj = Join-Path $root "src\CapsWriterTW.App\CapsWriterTW.App.csproj"
dotnet build $appProj -c Release
if ($LASTEXITCODE -ne 0) { throw "CapsWriterTW.App build failed" }

$appExe = Join-Path $root "src\CapsWriterTW.App\bin\Release\net48\CapsWriterTW.exe"
Copy-Item $appExe (Join-Path $buildTmp "CapsWriterTW.exe") -Force
Copy-Item $appExe (Join-Path $distDir "CapsWriterTW.exe") -Force

Write-Host "=== 3. Building CapsWriterTW.Setup (Release) ==="
$setupProj = Join-Path $root "src\CapsWriterTW.Setup\CapsWriterTW.Setup.csproj"
dotnet build $setupProj -c Release
if ($LASTEXITCODE -ne 0) { throw "CapsWriterTW.Setup build failed" }

$setupExe = Join-Path $root "src\CapsWriterTW.Setup\bin\Release\net48\CapsWriterTW-Setup.exe"
Copy-Item $setupExe (Join-Path $distDir "CapsWriterTW-Setup.exe") -Force

Write-Host "=== 4. Cleaning _build_tmp ==="
Remove-Item $buildTmp -Recurse -Force

Write-Host "=== 5. Zero-Personal-Info Audit ==="
$forbidden = @("PCAutoControl", "C:\Users\User", "sk-4c756", "2026\12")
$auditFail = $false
foreach ($target in @(
    (Join-Path $distDir "CapsWriterTW.exe"),
    (Join-Path $distDir "CapsWriterTW-Setup.exe")
)) {
    $bytes = [System.IO.File]::ReadAllBytes($target)
    $ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
    $utf16 = [System.Text.Encoding]::Unicode.GetString($bytes)
    foreach ($pat in $forbidden) {
        if ($ascii.IndexOf($pat, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $utf16.IndexOf($pat, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            Write-Host "AUDIT FAIL: '$pat' found in $target" -ForegroundColor Red
            $auditFail = $true
        }
    }
}
if ($auditFail) { throw "Zero-personal-info binary audit failed!" }
Write-Host "AUDIT PASS: Zero personal info or local build paths in dist/*.exe"

Get-ChildItem $distDir | Select-Object Name, @{N='SizeKB';E={[math]::Round($_.Length/1KB,1)}} | Format-Table -AutoSize
