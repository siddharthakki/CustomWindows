<#
.SYNOPSIS
  Builds Store-ready MSIX packages for Quay (x64 + arm64, bundled).

.EXAMPLE
  # Dev build with placeholder identity:
  powershell -File packaging\pack.ps1

  # Store build: copy these three values from Partner Center > Product identity.
  powershell -File packaging\pack.ps1 -Version 1.0.0.0 -IdentityName "12345YourName.Quay" `
      -Publisher "CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX" -PublisherDisplayName "Your Name"

  Upload out\package\Quay_<version>.msixbundle to Partner Center. The Store signs it; don't sign Store uploads.
  -CertPfx only signs a local test build (the cert's subject must equal -Publisher).
#>
param(
    [string]$Version = '0.3.0.0',
    [string[]]$Arch = @('x64', 'arm64'),
    [string]$IdentityName = 'Quay.Dock.Dev',
    [string]$Publisher = 'CN=QuayDev',
    [string]$PublisherDisplayName = 'Quay (dev build)',
    [string]$DisplayName = 'Quay',
    [string]$CertPfx,
    [string]$CertPassword
)
$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^\d+\.\d+\.\d+\.0$') { throw "Version must look like 1.2.3.0 (the Store requires the last part to be 0)." }
$semver = ($Version -split '\.')[0..2] -join '.'

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'out\package'
$kit = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory |
    Where-Object { $_.Name -match '^10\.' -and (Test-Path (Join-Path $_.FullName 'x64\makeappx.exe')) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $kit) { throw 'Windows SDK not found (makeappx.exe). Install the Windows 10/11 SDK.' }
$makeappx = Join-Path $kit.FullName 'x64\makeappx.exe'
$signtool = Join-Path $kit.FullName 'x64\signtool.exe'

if (-not (Test-Path (Join-Path $PSScriptRoot 'Assets\Square44x44Logo.png'))) { & (Join-Path $PSScriptRoot 'make-assets.ps1') | Out-Null }

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

$packages = @()
foreach ($a in $Arch) {
    Write-Host "== $a ==" -ForegroundColor Cyan
    $layout = Join-Path $out "layout-$a"
    dotnet publish (Join-Path $root 'src\Quay\Quay.csproj') -c Release -r "win-$a" --self-contained true `
        -p:PublishReadyToRun=true -p:Version=$semver -o $layout -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $a" }

    Copy-Item (Join-Path $PSScriptRoot 'Assets') (Join-Path $layout 'Assets') -Recurse
    $manifest = (Get-Content (Join-Path $PSScriptRoot 'AppxManifest.template.xml') -Raw).
        Replace('$IdentityName$', $IdentityName).Replace('$Publisher$', $Publisher).
        Replace('$PublisherDisplayName$', $PublisherDisplayName).Replace('$DisplayName$', $DisplayName).
        Replace('$Version$', $Version).Replace('$Arch$', $a)
    [System.IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, (New-Object System.Text.UTF8Encoding($false)))

    $msix = Join-Path $out "Quay_${Version}_$a.msix"
    & $makeappx pack /d $layout /p $msix /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed for $a" }
    $packages += $msix
}

$final = $packages
if ($packages.Count -gt 1) {
    $bundleDir = Join-Path $out 'bundle-input'
    New-Item -ItemType Directory -Force $bundleDir | Out-Null
    $packages | ForEach-Object { Copy-Item $_ $bundleDir }
    $bundle = Join-Path $out "Quay_$Version.msixbundle"
    & $makeappx bundle /d $bundleDir /p $bundle /bv $Version /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'makeappx bundle failed' }
    Remove-Item $bundleDir -Recurse -Force
    $final = @($bundle)
}

if ($CertPfx) {
    foreach ($f in $final) {
        & $signtool sign /fd SHA256 /f $CertPfx /p $CertPassword $f
        if ($LASTEXITCODE -ne 0) { throw "signing failed: $f" }
    }
}

Get-ChildItem $out -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
