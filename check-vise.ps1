$ErrorActionPreference='Stop'
if (!$env:BLU_ROOT) {throw 'Set BLU_ROOT to your BLU checkout'}
$env:BLU_HOME=Join-Path $env:TEMP ('blu-vise-check-'+[guid]::NewGuid())
[void][IO.Directory]::CreateDirectory($env:BLU_HOME)
Copy-Item "$env:LOCALAPPDATA\blu\launcher-settings.txt" $env:BLU_HOME
Set-Location $PSScriptRoot
Add-Type -AssemblyName PresentationFramework
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path '.\bin\BLU Launcher.exe').Path)
$t=$assembly.GetType('BluLauncher')
$l=[Activator]::CreateInstance($t)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$box=$t.GetField('editionBox',$flags).GetValue($l)
$box.SelectedIndex=0
$launch=$t.GetMethod('LaunchSettings',$flags)
$standard=$launch.Invoke($l,$null).FileName
if ($standard -ne (Join-Path $env:BLU_ROOT 'target\release\blu.exe')) {throw 'Unexpected standard runner'}
$folder=$t.GetProperty('ViseDir',$flags).GetValue($l,$null)
try { $t.GetMethod('StageVise').Invoke($null,@($standard,$standard,$folder)); throw 'Bad ZIP accepted' } catch { if ($_.Exception.GetBaseException().Message -notmatch 'SHA-256 mismatch') {throw}; 'Wrong digest rejected' }
[void][IO.Directory]::CreateDirectory($folder)
[IO.File]::WriteAllText((Join-Path $folder 'enabled.txt'),'0.8.0')
try { $launch.Invoke($l,$null).FileName; throw 'Missing bundle accepted' } catch { if ($_.Exception.GetBaseException().Message -notmatch 'VISE is missing') {throw}; 'Missing bundle rejected' }
$t.GetMethod('ToggleAllMods',$flags).Invoke($l,$null)
if ($launch.Invoke($l,$null).FileName -ne $standard) {throw 'Global off failed'}
$t.GetMethod('ToggleAllMods',$flags).Invoke($l,$null)
if ($t.GetProperty('XboxRunner',$flags).GetValue($l,$null) -ne (Join-Path $folder 'blu.exe')) {throw 'Restore failed'}
$box.SelectedIndex=1
if ($launch.Invoke($l,$null).FileName -notmatch 'ps5') {throw 'PS5 routing failed'}
"Routing passed. Isolated test settings in $env:BLU_HOME"
