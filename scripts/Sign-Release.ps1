<#
.SYNOPSIS
    Signs published AuraIsland binaries using a Microsoft Trusted Root Program RSA code-signing certificate
    (required for Windows 11 Smart App Control compliance).
.EXAMPLE
    .\scripts\Sign-Release.ps1 -Thumbprint "<YOUR_TRUSTED_CERT_SHA1>"
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Thumbprint,

    [string]$TargetExe = "$PSScriptRoot\..\src\AuraIsland.App\bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\AuraIsland.exe",
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

$signtool = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "\\x64\\signtool\.exe$" } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $signtool) {
    throw "signtool.exe not found under Windows Kits 10."
}

if (-not (Test-Path $TargetExe)) {
    throw "Published executable not found at: $TargetExe"
}

& $signtool sign /fd SHA256 /sha1 $Thumbprint /tr $TimestampUrl /td SHA256 $TargetExe
if ($LASTEXITCODE -ne 0) {
    throw "signtool exited with code $LASTEXITCODE"
}

& $signtool verify /pa $TargetExe
Write-Host "Successfully signed and verified: $TargetExe"
