# Read-only. Run powershell -File .\check-smooth.ps1 to check BLU's selected AnyPS5 profile.
$ErrorActionPreference='Stop'
$line=Get-Content "$env:LOCALAPPDATA\blu\launcher-settings.txt" | Where-Object {$_ -like 'ps.game=*'} | Select-Object -First 1
if (!$line) {throw 'No PS5 executable selected'}
$game=$line.Substring(8).Trim()
if (!(Test-Path -LiteralPath $game -PathType Leaf)) {throw "Missing game $game"}
Add-Type -TypeDefinition ((Get-Content (Join-Path $PSScriptRoot 'Smooth.cs') -Raw).Replace('static class SmoothMotion','public static class SmoothMotion'))
$name=''
$on=[SmoothMotion]::IsOn($game,4,[ref]$name)
[pscustomobject]@{Executable=$game;Profile=$name;SmoothMotionVulkanConfigured=$on}
