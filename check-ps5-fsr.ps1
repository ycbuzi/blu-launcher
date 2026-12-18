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
$box.SelectedIndex=1
$launch=$t.GetMethod('LaunchSettings',$flags)
$options=$t.GetField('psOptions',$flags).GetValue($l)
$options['ANYPS5_UPSCALER'].SelectedIndex=1
foreach ($strength in @(0.0,0.5,1.0)) {
    $options['ANYPS5_SHARPNESS'].Value=$strength
    $vars=$launch.Invoke($l,$null).EnvironmentVariables
    $expected=(2.0-2.0*$strength).ToString('0.0',[cultureinfo]::InvariantCulture)
    if ($vars['ANYPS5_UPSCALE'] -ne 'fsr' -or $vars['ANYPS5_FSR_SHARPNESS'] -ne $expected -or $vars['ANYPS5_UPSCALER'] -ne 'fsr1') {throw "Bad FSR settings at $strength"}
}
$options['ANYPS5_UPSCALER'].SelectedIndex=0
$vars=$launch.Invoke($l,$null).EnvironmentVariables
if ($vars['ANYPS5_UPSCALE'] -or $vars['ANYPS5_FSR_SHARPNESS']) {throw 'Bilinear leaked FSR'}
'PS5 FSR and bilinear settings passed'
