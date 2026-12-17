<#
.SYNOPSIS
  Builds out\installer\QuaySetup.exe: one file that installs Quay for the current user (no admin needed).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File packaging\installer\build-installer.ps1

  Uses only what ships with Windows and the .NET SDK: dotnet publish makes a single self-contained Quay.exe (left uncompressed: a compressed one is unpacked into
  memory at every start, which cost about 70 MB of RAM; the setup's own compression keeps the download small),
  and IExpress (built into Windows) wraps it with install.ps1 and uninstall.ps1 into a self-extracting setup.
  The setup is unsigned, so SmartScreen warns on other PCs until it is code-signed.
#>
param([string]$Arch = 'x64')
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$out = Join-Path $root 'out\installer'
$stage = Join-Path $out 'stage'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

Write-Host "Publishing Quay ($Arch, Release, single file)..." -ForegroundColor Cyan
dotnet publish (Join-Path $root 'src\Quay\Quay.csproj') -c Release -r "win-$Arch" --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -o (Join-Path $out 'publish') -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

Copy-Item (Join-Path $out 'publish\Quay.exe') $stage
Copy-Item (Join-Path $PSScriptRoot 'install.ps1'), (Join-Path $PSScriptRoot 'uninstall.ps1') $stage

$setup = Join-Path $out 'QuaySetup.exe'
$sed = @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=1
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$setup
FriendlyName=Quay Setup
AppLaunched=powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File install.ps1
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
SourceFiles=SourceFiles
[Strings]
FILE0="Quay.exe"
FILE1="install.ps1"
FILE2="uninstall.ps1"
[SourceFiles]
SourceFiles0=$stage\
[SourceFiles0]
%FILE0%=
%FILE1%=
%FILE2%=
"@
$sedPath = Join-Path $out 'quay.sed'
Set-Content -Path $sedPath -Value $sed -Encoding ASCII

Write-Host 'Wrapping into QuaySetup.exe...' -ForegroundColor Cyan
Start-Process (Join-Path $env:WINDIR 'System32\iexpress.exe') -ArgumentList '/N', '/Q', $sedPath -Wait -NoNewWindow
if (-not (Test-Path $setup)) { throw 'IExpress did not produce QuaySetup.exe' }

Remove-Item $stage, (Join-Path $out 'publish'), $sedPath -Recurse -Force
Get-Item $setup | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
