param(
    [Parameter(Mandatory=$true)][string]$JdkHome,
    [Parameter(Mandatory=$true)][string]$AndroidJar,
    [Parameter(Mandatory=$true)][string]$D8Jar
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$nativeRoot = Join-Path $projectRoot 'source/LilyMod/native'
$outputClasses = Join-Path ([System.IO.Path]::GetTempPath()) ('lily-native-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $outputClasses | Out-Null
& (Join-Path $JdkHome 'bin/javac.exe') -source 8 -target 8 -encoding UTF-8 -classpath $AndroidJar -d $outputClasses (Join-Path $nativeRoot 'NativeUiBridge.java')
if ($LASTEXITCODE -ne 0) { throw 'javac failed' }
$classes = Get-ChildItem -LiteralPath $outputClasses -Recurse -Filter '*.class' | Select-Object -ExpandProperty FullName
& (Join-Path $JdkHome 'bin/java.exe') -cp $D8Jar com.android.tools.r8.D8 --min-api 26 --lib $AndroidJar --output $nativeRoot $classes
if ($LASTEXITCODE -ne 0) { throw 'd8 failed' }
Write-Output "Built $nativeRoot/classes.dex; intermediate classes: $outputClasses"
