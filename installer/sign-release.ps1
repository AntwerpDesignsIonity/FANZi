<#
.SYNOPSIS
    Signs FANZi by Ionity binaries (app EXE + Inno Setup installer EXE) using Windows Authenticode (SHA-256 + RFC 3161 timestamp).
.DESCRIPTION
    Supports:
    1) Commercial CA / EV / OV .pfx certificate via -PfxPath and -PfxPassword
    2) Installed Windows Certificate Store thumbprint (e.g. hardware token or Azure Trusted Signing) via -Thumbprint
    3) Local Ionity Global (Pty) Ltd Authenticode certificate (auto-created in Cert:\CurrentUser\My when neither is passed)
#>
param(
    [Parameter(Mandatory = $true)]
    [string[]]$Files,
    [string]$PfxPath = "",
    [string]$PfxPassword = "",
    [string]$Thumbprint = "",
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

$signtool = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -like "*\x64\signtool.exe" } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $signtool) {
    throw "signtool.exe not found in Windows Kits 10."
}

if ([string]::IsNullOrWhiteSpace($PfxPath) -and [string]::IsNullOrWhiteSpace($Thumbprint)) {
    $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
        Where-Object { $_.Subject -like "*Ionity Global*" -and $_.NotAfter -gt (Get-Date) } |
        Select-Object -First 1

    if (-not $cert) {
        Write-Host "Creating local Ionity Global (Pty) Ltd Authenticode code-signing certificate..."
        $cert = New-SelfSignedCertificate `
            -Type CodeSigningCert `
            -Subject "CN=Ionity Global (Pty) Ltd, O=Ionity Global (Pty) Ltd, L=Johannesburg, C=ZA" `
            -FriendlyName "Ionity Global (Pty) Ltd — FANZi Code Signing" `
            -KeyAlgorithm RSA `
            -KeyLength 3072 `
            -HashAlgorithm SHA256 `
            -NotAfter (Get-Date).AddYears(5) `
            -CertStoreLocation "Cert:\CurrentUser\My"
    }
    $Thumbprint = $cert.Thumbprint
    Write-Host "Using Authenticode cert: $($cert.Subject) [$Thumbprint]"
}

foreach ($file in $Files) {
    if (-not (Test-Path $file)) { throw "File not found: $file" }
    Write-Host "Signing $file ..."
    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        & $signtool sign /fd SHA256 /f $PfxPath /p $PfxPassword /tr $TimestampUrl /td SHA256 /d "FANZi by Ionity" /du "https://github.com/Ionity-Global-Pty-Ltd/FANZi-by-Ionity" $file
    } else {
        & $signtool sign /fd SHA256 /sha1 $Thumbprint /tr $TimestampUrl /td SHA256 /d "FANZi by Ionity" /du "https://github.com/Ionity-Global-Pty-Ltd/FANZi-by-Ionity" $file
    }
    if ($LASTEXITCODE -ne 0) { throw "signtool failed for $file (exit $LASTEXITCODE)" }
}

Write-Host "All binaries signed successfully with SHA-256 + RFC 3161 timestamp."
