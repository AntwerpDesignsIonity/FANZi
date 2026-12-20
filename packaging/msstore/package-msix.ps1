# FANZi IO-nity - Microsoft Store MSIX Packaging Script (Version 1+)
# ASCII only so Windows PowerShell 5.1 parses cleanly without BOM issues.
#
# Usage:
#   .\packaging\msstore\package-msix.ps1 `
#       -PackageName "IonityGlobalPtyLtd.FANZiIO-nity" `
#       -Publisher "CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX" `
#       -PublisherDisplayName "Ionity Global (Pty) Ltd" `
#       -StoreVersion "1.0.0.0"

param(
    [string]$PackageName = "IonityGlobal.FANZibyIonity",
    [string]$Publisher = "CN=B9903C8B-906B-4173-BE4B-E62A17109211",
    [string]$PublisherDisplayName = "Ionity Global",
    [string]$StoreVersion = "9.0.0.0",
    [bool]$IncludeAllowElevation = $false,
    [switch]$TestSign
)

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path "$PSScriptRoot\..\..").Path
$ProjectPath = Join-Path $RepoRoot "src\Fanzi.FanControl\Fanzi.FanControl.csproj"
$LogoSource = Join-Path $RepoRoot "src\Fanzi.FanControl\Assets\ionity-logo.png"
$TemplatePath = Join-Path $PSScriptRoot "AppxManifest.template.xml"

$StageDir = Join-Path $RepoRoot "publish\msstore-stage-x64"
$AssetsDir = Join-Path $StageDir "Assets"
$OutDir = Join-Path $RepoRoot "dist\msstore"
$ListingAssetsDir = Join-Path $OutDir "store-listing-assets"

# Validate 4-part MSIX version (Major.Minor.Build.Revision)
if ($StoreVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw "StoreVersion must be 4-part numeric (e.g. 1.0.0.0). Got: $StoreVersion"
}

# Locate Windows SDK makeappx.exe (and signtool.exe if TestSign)
$MakeAppx = Get-ChildItem -Path "C:\Program Files (x86)\Windows Kits\10\bin" -Filter "makeappx.exe" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.Directory.Name -eq "x64" } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $MakeAppx) {
    throw "Windows 10/11 SDK makeappx.exe not found under C:\Program Files (x86)\Windows Kits\10\bin"
}

Write-Host ""
Write-Host "  ======================================================" -ForegroundColor Cyan
Write-Host ("    FANZi IO-nity - Microsoft Store MSIX v{0}" -f $StoreVersion) -ForegroundColor Cyan
Write-Host ("    Package:   {0}" -f $PackageName) -ForegroundColor DarkGray
Write-Host ("    Publisher: {0}" -f $Publisher) -ForegroundColor DarkGray
Write-Host "  ======================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Clean staging directory
if (Test-Path $StageDir) { Remove-Item -Recurse -Force $StageDir }
New-Item -ItemType Directory -Force -Path $StageDir, $AssetsDir, $OutDir, $ListingAssetsDir | Out-Null

# 2. Publish self-contained unpacked win-x64 build (recommended by Microsoft for MSIX block-map delta updates)
Write-Host "[1/4] Publishing self-contained win-x64 app for MSIX..." -ForegroundColor Cyan
& dotnet publish $ProjectPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:StoreMsixBuild=true `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $StageDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# 3. Generate all required Microsoft Store MSIX PNG tile/logo assets from ionity-logo.png
Write-Host "[2/4] Generating Microsoft Store visual assets..." -ForegroundColor Cyan
Add-Type -AssemblyName System.Drawing

function New-StoreAsset {
    param(
        [string]$SourcePath,
        [string]$DestPath,
        [int]$Width,
        [int]$Height,
        [double]$LogoScale = 0.78,
        [string]$BgHex = ""
    )
    $src = [System.Drawing.Image]::FromFile($SourcePath)
    $bmp = New-Object System.Drawing.Bitmap($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

        if ([string]::IsNullOrEmpty($BgHex)) {
            $g.Clear([System.Drawing.Color]::Transparent)
        } else {
            $g.Clear([System.Drawing.ColorTranslator]::FromHtml($BgHex))
        }

        $targetBox = [int][Math]::Floor([Math]::Min($Width, $Height) * $LogoScale)
        $ratio = [Math]::Min($targetBox / [double]$src.Width, $targetBox / [double]$src.Height)
        $drawW = [int][Math]::Round($src.Width * $ratio)
        $drawH = [int][Math]::Round($src.Height * $ratio)
        $x = [int][Math]::Floor(($Width - $drawW) / 2.0)
        $y = [int][Math]::Floor(($Height - $drawH) / 2.0)

        $g.DrawImage($src, $x, $y, $drawW, $drawH)
        $bmp.Save($DestPath, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $g.Dispose()
        $bmp.Dispose()
        $src.Dispose()
    }
}

$assetSpecs = @(
    @{ File = "StoreLogo.png";                                  W = 50;  H = 50;  Scale = 0.86; Bg = "" },
    @{ File = "Square44x44Logo.png";                            W = 44;  H = 44;  Scale = 0.86; Bg = "" },
    @{ File = "Square44x44Logo.targetsize-24_altform-unplated.png"; W = 24; H = 24; Scale = 0.90; Bg = "" },
    @{ File = "Square44x44Logo.targetsize-48_altform-unplated.png"; W = 48; H = 48; Scale = 0.90; Bg = "" },
    @{ File = "Square71x71Logo.png";                            W = 71;  H = 71;  Scale = 0.78; Bg = "" },
    @{ File = "Square150x150Logo.png";                          W = 150; H = 150; Scale = 0.72; Bg = "" },
    @{ File = "Wide310x150Logo.png";                            W = 310; H = 150; Scale = 0.72; Bg = "" },
    @{ File = "Square310x310Logo.png";                          W = 310; H = 310; Scale = 0.68; Bg = "" },
    @{ File = "SplashScreen.png";                               W = 620; H = 300; Scale = 0.58; Bg = "#050A12" }
)

foreach ($a in $assetSpecs) {
    New-StoreAsset -SourcePath $LogoSource -DestPath (Join-Path $AssetsDir $a.File) -Width $a.W -Height $a.H -LogoScale $a.Scale -BgHex $a.Bg
}

# Store Listing 300x300 App Icon (uploaded in Partner Center Store Listing)
New-StoreAsset -SourcePath $LogoSource -DestPath (Join-Path $ListingAssetsDir "StoreIcon-300x300.png") -Width 300 -Height 300 -LogoScale 0.78 -BgHex "#050A12"

# 4. Stamp AppxManifest.xml
Write-Host "[3/4] Writing AppxManifest.xml..." -ForegroundColor Cyan
$elevationXml = if ($IncludeAllowElevation) { "`r`n    <rescap:Capability Name=`"allowElevation`" />" } else { "" }
$manifest = Get-Content -Raw -Path $TemplatePath
$manifest = $manifest.Replace("__PACKAGE_NAME__", $PackageName)
$manifest = $manifest.Replace("__PUBLISHER__", $Publisher)
$manifest = $manifest.Replace("__PUBLISHER_DISPLAY_NAME__", $PublisherDisplayName)
$manifest = $manifest.Replace("__VERSION__", $StoreVersion)
$manifest = $manifest.Replace("__ELEVATION_CAPABILITY__", $elevationXml)
Set-Content -Path (Join-Path $StageDir "AppxManifest.xml") -Value $manifest -Encoding UTF8

# 5. Pack MSIX with MakeAppx
$MsixName = "FANZi-by-Ionity-v$StoreVersion-win-x64.msix"
$MsixPath = Join-Path $OutDir $MsixName
if (Test-Path $MsixPath) { Remove-Item -Force $MsixPath }

Write-Host "[4/4] Packing MSIX via MakeAppx..." -ForegroundColor Cyan
& $MakeAppx pack /d $StageDir /p $MsixPath /o
if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed with exit code $LASTEXITCODE" }

# Optional local sideload test signing (NOT required for Partner Center upload - Store signs automatically)
if ($TestSign) {
    $SignTool = Get-ChildItem -Path "C:\Program Files (x86)\Windows Kits\10\bin" -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq "x64" } |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName
    if (-not $SignTool) { throw "signtool.exe not found" }

    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $Publisher } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature -FriendlyName "FANZi Local Test Sign" -CertStoreLocation "Cert:\CurrentUser\My" -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
    }
    & $SignTool sign /fd SHA256 /sha1 $cert.Thumbprint $MsixPath
    if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE" }
}

$hash = (Get-FileHash -Path $MsixPath -Algorithm SHA256).Hash
$sizeMB = [math]::Round((Get-Item $MsixPath).Length / 1MB, 1)
"$hash  $MsixName" | Set-Content (Join-Path $OutDir "SHA256SUMS-msstore.txt")

Write-Host ""
Write-Host "  [DONE] Microsoft Store MSIX ready!" -ForegroundColor Green
Write-Host ("  File:   {0} ({1} MB)" -f $MsixPath, $sizeMB) -ForegroundColor White
Write-Host ("  SHA256: {0}" -f $hash) -ForegroundColor Gray
if ($Publisher -like "*00000000*") {
    Write-Host ""
    Write-Host "  NOTE: Re-run with your real Partner Center -PackageName and -Publisher" -ForegroundColor Yellow
    Write-Host "        from Partner Center -> Product management -> Product Identity" -ForegroundColor Yellow
    Write-Host "        before uploading to Microsoft Store." -ForegroundColor Yellow
}
Write-Host ""
