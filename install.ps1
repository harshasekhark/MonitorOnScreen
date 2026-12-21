# Installs MonitorOnScreen for the current user and starts it with Windows. -Uninstall removes it.
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$name = 'MonitorOnScreen'
$folder = "$env:LOCALAPPDATA\Programs\$name"
$exe = "$folder\$name.exe"
$shortcut = "$([Environment]::GetFolderPath('Programs'))\$name.lnk"
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# A running copy keeps the file locked.
Get-Process $name -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id; $_.WaitForExit(5000) | Out-Null }

if ($Uninstall) {
    Remove-ItemProperty $runKey $name -ErrorAction SilentlyContinue
    Remove-Item $shortcut, $exe -ErrorAction SilentlyContinue
    if ((Test-Path $folder) -and -not (Get-ChildItem $folder)) { Remove-Item $folder }
    Write-Output "Removed. Your settings remain in $env:APPDATA\$name"
    return
}

& "$PSScriptRoot\build.ps1"
New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item "$PSScriptRoot\bin\$name.exe" $exe -Force

$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.WorkingDirectory = $folder
$link.Description = 'On-screen system monitor'
$link.Save()

New-ItemProperty $runKey $name -Value "`"$exe`"" -PropertyType String -Force | Out-Null
Start-Process $exe
Write-Output "Installed to $folder. It starts when you sign in to Windows."
