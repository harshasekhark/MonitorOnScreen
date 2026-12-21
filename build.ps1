# Builds MonitorOnScreen.exe with the C# compiler that ships with Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force "$root\bin" | Out-Null

$references = 'System.dll', 'System.Core.dll', 'System.Xaml.dll', 'System.Drawing.dll',
    'System.Windows.Forms.dll', 'System.Web.Extensions.dll',
    'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll' |
    ForEach-Object { "/reference:$framework\$_" }

& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    "/out:$root\bin\MonitorOnScreen.exe" "/resource:$root\src\Widget.xaml,Widget.xaml" "/resource:$root\assets\logo.png,logo.png" `
    "/win32icon:$root\assets\app.ico" $references `
    (Get-ChildItem "$root\src\*.cs").FullName
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Output "Built $root\bin\MonitorOnScreen.exe"
