# Quay installer: runs from the self-extracting package (packaging\installer\build-installer.ps1).
# Installs for the current user only: no admin rights, nothing outside the user's own profile.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

function Show-Message([string]$text, [string]$icon = 'Information') {
    [System.Windows.Forms.MessageBox]::Show($text, 'Quay', 'OK', $icon) | Out-Null
}

try {
    $src = $PSScriptRoot
    $dest = Join-Path $env:LOCALAPPDATA 'Programs\Quay'
    $exe = Join-Path $dest 'Quay.exe'
    $version = (Get-Item (Join-Path $src 'Quay.exe')).VersionInfo.ProductVersion

    # An older Quay may be running: ask it to quit properly (it puts the Windows taskbar back), then replace it.
    if (Test-Path $exe) {
        Start-Process $exe -ArgumentList '--quit' -Wait -WindowStyle Hidden
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Process Quay -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
        if (Get-Process Quay -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
            Show-Message "Quay is still running and could not be closed. Quit it from the dock menu (right-click the divider, then Quit Quay) and run the installer again." 'Warning'
            exit 1
        }
    }

    # A cleanup left by an earlier uninstall must not remove this new install at the next sign-in.
    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'QuayCleanup' -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item (Join-Path $src 'Quay.exe') $exe -Force
    Copy-Item (Join-Path $src 'uninstall.ps1') (Join-Path $dest 'uninstall.ps1') -Force

    # Start menu entry, and start at sign-in like the taskbar it replaces.
    $shell = New-Object -ComObject WScript.Shell
    $programs = [Environment]::GetFolderPath('Programs')
    $startup = [Environment]::GetFolderPath('Startup')
    foreach ($lnkPath in @((Join-Path $programs 'Quay.lnk'), (Join-Path $startup 'Quay.lnk'))) {
        $lnk = $shell.CreateShortcut($lnkPath)
        $lnk.TargetPath = $exe
        $lnk.WorkingDirectory = $env:USERPROFILE
        $lnk.Description = 'Quay dock'
        $lnk.Save()
    }
    # A second Start menu entry that always gives the Windows taskbar back.
    $restore = $shell.CreateShortcut((Join-Path $programs 'Quay - Restore Windows taskbar.lnk'))
    $restore.TargetPath = $exe
    $restore.Arguments = '--restore-taskbar'
    $restore.Description = 'Shows the Windows taskbar again'
    $restore.Save()

    # Listed in Settings > Apps, with a working Uninstall button.
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Quay'
    New-Item -Path $key -Force | Out-Null
    $uninstall = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$dest\uninstall.ps1`""
    $values = @{
        DisplayName = 'Quay'; DisplayVersion = $version; Publisher = 'Quay'; DisplayIcon = $exe
        InstallLocation = $dest; UninstallString = $uninstall; QuietUninstallString = "$uninstall -Quiet"
    }
    foreach ($k in $values.Keys) { Set-ItemProperty -Path $key -Name $k -Value $values[$k] }
    Set-ItemProperty -Path $key -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty -Path $key -Name NoRepair -Value 1 -Type DWord
    Set-ItemProperty -Path $key -Name EstimatedSize -Value ([int]((Get-Item $exe).Length / 1KB)) -Type DWord

    Start-Process $exe -WorkingDirectory $env:USERPROFILE
    Show-Message "Quay $version is installed and starting.`n`nIt starts when you sign in. To remove it: Settings > Apps > Installed apps > Quay > Uninstall."
}
catch {
    Show-Message "Quay could not be installed:`n`n$($_.Exception.Message)" 'Error'
    exit 1
}
