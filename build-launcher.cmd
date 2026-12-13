@echo off
rem Builds bin\BLU Launcher.exe from BluLauncher.cs, Editions.cs and LauncherUi.xaml (WPF) with the .NET Framework's own compiler (no SDK needed).
setlocal
set "SRC=%~dp0BluLauncher.cs"
set "OUTDIR=%~dp0bin"
if not exist "%OUTDIR%" mkdir "%OUTDIR%"
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo -target:winexe -optimize -r:System.Management.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll -r:System.Xaml.dll -r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationFramework.dll" -r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll" -r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll" -resource:"%~dp0LauncherUi.xaml",LauncherUi.xaml -out:"%OUTDIR%\BLU Launcher.exe" "%SRC%" "%~dp0Editions.cs"
