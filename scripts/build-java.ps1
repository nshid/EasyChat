$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$javaRoot = Join-Path $root 'src\java\EasyChat'
$srcDir = Join-Path $javaRoot 'src'
$outClasses = Join-Path $javaRoot 'out\classes'
$assetsOut = Join-Path $outClasses 'assets'
$artifactsDir = Join-Path $root 'artifacts'

if (Test-Path $outClasses) { Remove-Item $outClasses -Recurse -Force }
New-Item -ItemType Directory -Force -Path $outClasses, $assetsOut, $artifactsDir | Out-Null

# Bundle shared logo & notification sound inside the JAR
Copy-Item (Join-Path $root 'src\EasyChat\Assets\easychat-logo.png') (Join-Path $assetsOut 'easychat-logo.png') -Force
Copy-Item (Join-Path $root 'src\EasyChat\Assets\button-46.wav') (Join-Path $assetsOut 'button-46.wav') -Force

$sources = Get-ChildItem -Path $srcDir -Recurse -Filter '*.java' | ForEach-Object { $_.FullName }
& javac --release 17 -encoding UTF-8 -d $outClasses $sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$manifest = Join-Path $javaRoot 'out\MANIFEST.MF'
Set-Content -Path $manifest -Value "Main-Class: com.easychat.EasyChatApp`r`n" -Encoding ASCII

$jarVersioned = Join-Path $artifactsDir 'EasyChat-v1.0.0-crossplatform.jar'
$jarLatest = Join-Path $artifactsDir 'EasyChat.jar'

& jar cfm $jarVersioned $manifest -C $outClasses .
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item $jarVersioned $jarLatest -Force

Write-Output "Built cross-platform JARs:"
Get-Item $jarVersioned, $jarLatest | Select-Object Name, Length | Format-Table -AutoSize
