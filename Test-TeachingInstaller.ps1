# Run the actual [Files] and [Code] sections with isolated paths and no registration.
param([Parameter(Mandatory)][string]$PayloadDir, [string]$Compiler='ISCC.exe')
$ErrorActionPreference='Stop'
$dir = New-Item -ItemType Directory (Join-Path $PSScriptRoot ('dist\smoke-' + [guid]::NewGuid().ToString('N')))
$app = Join-Path $dir 'app'
$script = Get-Content (Join-Path $PSScriptRoot 'Teaching.iss') -Raw
$files = $script.Substring($script.IndexOf('[Files]'),$script.IndexOf('[Registry]')-$script.IndexOf('[Files]'))
$code = $script.Substring($script.IndexOf('[Code]')).Replace('{localappdata}','{app}\mockLocal').Replace('{userappdata}','{app}\mockRoaming')
@"
[Setup]
AppName=TeachingInstallerTest
AppVersion=1
DefaultDirName=$app
PrivilegesRequired=lowest
Uninstallable=no
UsePreviousAppDir=no
CloseApplications=no
OutputDir=.
OutputBaseFilename=check
Compression=none
$files
$code
"@ | Set-Content "$dir\test.iss" -Encoding utf8BOM
& $Compiler /Q "/DPayloadDir=$PayloadDir" "$dir\test.iss"
if ($LASTEXITCODE) { throw 'Smoke build failed' }
function Invoke-TeachingSetupTest([string]$scenario) {
    $log = Join-Path $dir "$scenario.log"
    $argsList = @('/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES',('/LOG="' + $log + '"'))
    $process = Start-Process -FilePath "$dir\check.exe" -WindowStyle Hidden -ArgumentList $argsList -PassThru -Wait
    if ($process.ExitCode -ne 0) { Get-Content $log -Tail 12; throw "Installer failed in $scenario" }
    foreach ($file in Get-ChildItem -LiteralPath $PayloadDir -Recurse -File) {
        $path = $file.FullName.Substring($PayloadDir.Length+1)
        if ((Get-FileHash -LiteralPath "$app\$path").Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw $path }
    }
    Write-Output "PASS $scenario"
}
Invoke-TeachingSetupTest 'clean'
New-Item -ItemType Directory -Path "$app\mockRoaming\Ink Canvas","$app\Plugins\Other" | Out-Null
$cases = @{'mockRoaming\Ink Canvas\Settings.json'='Settings.json';'Settings.json'='LegacySettings.json';'Plugins\plugins.json'='plugins.json'}
foreach ($path in $cases.Keys) { Set-Content -LiteralPath "$app\$path" -Value $path }
Set-Content "$app\Plugins\Other\keep.txt" 'other'
Set-Content "$app\Ink Canvas Ultra.exe" 'previous'
Invoke-TeachingSetupTest 'upgrade'
$backup = @(Get-ChildItem "$app\mockLocal\Ink Canvas Ultra\SetupBackup" -Directory)
if ($backup.Count -ne 1) { throw 'Missing backup directory' }
foreach ($path in $cases.Keys) {
    $copy = Join-Path $backup[0].FullName $cases[$path]
    if ((Get-Content -LiteralPath "$app\$path") -ne $path -or (Get-Content -LiteralPath $copy) -ne $path) { throw $path }
}
if ((Get-Content "$app\Plugins\Other\keep.txt") -ne 'other') { throw 'Unrelated plugin changed' }
Write-Output 'PASS settings, plugin state, existing plugin and all three backup copies'
