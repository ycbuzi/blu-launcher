@echo off
rem Builds bin\BLU Launcher.exe from BluLauncher.cs, Editions.cs, Runs.cs, Pad.cs, Update.cs, Smooth.cs, Mods.cs, Vise.cs and LauncherUi.xaml (WPF) with the .NET Framework's own compiler (no SDK needed).
setlocal
set "SRC=%~dp0BluLauncher.cs"
rem Optional argument: the exe to write instead of bin\BLU Launcher.exe.
set "OUT=%~1"
if "%OUT%"=="" set "OUT=%~dp0bin\BLU Launcher.exe"
for %%F in ("%OUT%") do if not exist "%%~dpF" mkdir "%%~dpF"
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo -target:winexe -optimize -r:System.Management.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll -r:System.Xaml.dll -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll -r:Microsoft.VisualBasic.dll -r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationFramework.dll" -r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll" -r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll" -resource:"%~dp0LauncherUi.xaml",LauncherUi.xaml -out:"%OUT%" "%SRC%" "%~dp0Editions.cs" "%~dp0Runs.cs" "%~dp0Pad.cs" "%~dp0Update.cs" "%~dp0Smooth.cs" "%~dp0Mods.cs" "%~dp0Vise.cs"
