# Quay uninstaller: started from Settings > Apps. Removes what install.ps1 added; keeps the user's settings.
param([switch]$Quiet)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

$dest = $PSScriptRoot
$exe = Join-Path $dest 'Quay.exe'

if (-not $Quiet) {
    $answer = [System.Windows.Forms.MessageBox]::Show('Remove Quay from this PC? Your Windows taskbar comes back.', 'Uninstall Quay', 'YesNo', 'Question')
    if ($answer -ne 'Yes') { exit 0 }
}

try {
    if (Test-Path $exe) {
        Start-Process $exe -ArgumentList '--quit' -Wait -WindowStyle Hidden
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Process Quay -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
        # Make sure the taskbar is back even if the dock was not running cleanly.
        Start-Process $exe -ArgumentList '--restore-taskbar' -Wait -WindowStyle Hidden
    }

    $programs = [Environment]::GetFolderPath('Programs')
    $startup = [Environment]::GetFolderPath('Startup')
    foreach ($lnk in @((Join-Path $programs 'Quay.lnk'), (Join-Path $programs 'Quay - Restore Windows taskbar.lnk'), (Join-Path $startup 'Quay.lnk'))) {
        if (Test-Path $lnk) { Remove-Item $lnk -Force }
    }
    Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Quay' -Recurse -Force -ErrorAction SilentlyContinue
    # Quay.exe can stay locked for a moment after it exits (antivirus scans), so retry. An app that an older
    # Quay opened can keep the then-empty folder in use until it closes: remove that at the next sign-in.
    $lastError = $null
    for ($i = 0; $i -lt 20 -and (Test-Path $dest); $i++) {
        try { Remove-Item $dest -Recurse -Force -ErrorAction Stop }
        catch { $lastError = $_.Exception.Message; Start-Sleep -Milliseconds 500 }
    }
    if (Test-Path $dest) {
        $logDir = Join-Path $env:LOCALAPPDATA 'Quay'
        New-Item -ItemType Directory -Force $logDir | Out-Null
        Add-Content (Join-Path $logDir 'uninstall.log') "$(Get-Date -Format s) folder removal left for next sign-in: $lastError"
        $runOnce = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce'
        Set-ItemProperty -Path $runOnce -Name 'QuayCleanup' -Value "cmd.exe /c rd /s /q `"$dest`""
    }

    if (-not $Quiet) {
        [System.Windows.Forms.MessageBox]::Show("Quay was removed. Your settings stay in $env:LOCALAPPDATA\Quay in case you reinstall; delete that folder to remove them too.", 'Quay', 'OK', 'Information') | Out-Null
    }
}
catch {
    if (-not $Quiet) { [System.Windows.Forms.MessageBox]::Show("Quay could not be fully removed:`n`n$($_.Exception.Message)", 'Quay', 'OK', 'Error') | Out-Null }
    exit 1
}
