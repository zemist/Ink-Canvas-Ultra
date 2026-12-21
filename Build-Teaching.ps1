param([string]$Compiler = 'ISCC.exe', [string]$MSBuild = '')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = (Get-Content AutomaticUpdateVersionControl.txt -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+\.[1-9]\d*$') { throw 'Expected a four-part custom version' }
if (!(Select-String -Path Teaching.iss -SimpleMatch -Pattern ('#define MyAppVersion "' + $version + '"'))) { throw 'Installer version mismatch' }

# Use VS MSBuild for a clean checkout with Windows COM references.
# dotnet build works when the interop DLLs in Directory.Build.targets are available.
if ($MSBuild) {
    & $MSBuild 'Ink Canvas\Ink Canvas.csproj' /restore /p:Configuration=Release /v:minimal
} else {
    & dotnet build 'Ink Canvas\Ink Canvas.csproj' -c Release -v:q
}
if ($LASTEXITCODE) { throw 'Application build failed' }
$base = 'Ink Canvas\bin\Release'
if ([Reflection.AssemblyName]::GetAssemblyName((Resolve-Path "$base\Ink Canvas Ultra.exe").Path).Version.ToString() -ne $version) { throw 'App version mismatch' }
foreach ($project in 'CloudAlbum','CloudAlbum.Tests') {
    & dotnet build $project -c Release -v:q
    if ($LASTEXITCODE) { throw "Build failed for $project" }
}
function Copy-TeachingAlbum([string]$Target) {
    $folder = New-Item -ItemType Directory -Force "$Target\Plugins\CloudAlbum"
    Copy-Item CloudAlbum\bin\Release\net472\CloudAlbum.dll,CloudAlbum\bin\Release\net472\plugin.icplugin $folder
}
$test = 'CloudAlbum.Tests\bin\Release\net472'
Copy-TeachingAlbum $test
& "$test\Tests.exe"
if ($LASTEXITCODE) { throw 'CloudAlbum tests failed' }

$stage = New-Item -ItemType Directory ("dist\payload-" + [guid]::NewGuid().ToString('N'))
Copy-TeachingAlbum $stage.FullName
$files = @('Ink Canvas Ultra.exe','Ink Canvas Ultra.exe.config','AForge.dll','AForge.Imaging.dll','AForge.Math.dll',
    'AForge.Video.DirectShow.dll','AForge.Video.dll','IACore.dll','IALoader.dll','IAWinFX.dll','iNKORE.UI.WPF.dll',
    'iNKORE.UI.WPF.Modern.Controls.dll','iNKORE.UI.WPF.Modern.dll','Interop.IWshRuntimeLibrary.dll',
    'Microsoft.Office.Interop.PowerPoint.dll','Newtonsoft.Json.dll','Office.dll','OSVersionExt.dll','System.ValueTuple.dll')
foreach ($file in $files) { Copy-Item -LiteralPath "$base\$file" $stage }
$icons = New-Item -ItemType Directory "$stage\Resources\Icons"
Copy-Item "$base\Resources\Icons\file-*.ico" $icons
Copy-Item LICENSE $stage
Copy-Item CloudAlbum\README.md "$stage\CloudAlbum.txt"
& "$PSScriptRoot\Test-TeachingInstaller.ps1" -PayloadDir $stage.FullName -Compiler $Compiler
& $Compiler "/DPayloadDir=$($stage.FullName)" 'Teaching.iss'
if ($LASTEXITCODE) { throw 'ISCC failed' }
$setup = Get-Item "dist\Ink.Canvas.Ultra.V$version.Setup.exe"
if ($setup.VersionInfo.FileVersion.Trim() -ne $version) { throw 'Setup version mismatch' }
Copy-Item AutomaticUpdateVersionControl.txt dist
Get-FileHash -LiteralPath $setup.FullName | Format-List
