# Builds MaxaBackup on Windows into .\dist (service + window + 7-Zip).
# -Sign: our programs, the installer and the uninstaller are signed with the script in $env:MAXASOFT_SIGN (0.8.0).
# Needs the .NET 10 SDK. 7-Zip: 7z.exe and 7z.dll are taken from C:\Program Files\7-Zip
# (or put them in .\third_party\7-Zip yourself). 7-Zip is LGPL: its license goes with it.
param([switch]$Sign)
$ErrorActionPreference = 'Stop'
if ($Sign -and -not (Test-Path -LiteralPath "$env:MAXASOFT_SIGN")) { throw 'MAXASOFT_SIGN: the signing script was not found.' }
$root = $PSScriptRoot
$dist = Join-Path $root 'dist\MaxaBackup'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

dotnet test (Join-Path $root 'tests\MaxaBackup.Core.Tests') -c Release
dotnet publish (Join-Path $root 'src\MaxaBackup.Service') -c Release -r win-x64 --self-contained false -o $dist
dotnet publish (Join-Path $root 'src\MaxaBackup.App') -c Release -r win-x64 --self-contained false -o $dist
# The screen helper for remote desktop (0.3.0), started by the service.
dotnet publish (Join-Path $root 'src\MaxaBackup.Desktop') -c Release -r win-x64 --self-contained false -o $dist

$sevenZipSource = Join-Path $root 'third_party\7-Zip'
if (-not (Test-Path (Join-Path $sevenZipSource '7z.exe'))) { $sevenZipSource = Join-Path $env:ProgramFiles '7-Zip' }
$sevenZipTarget = Join-Path $dist '7-Zip'
New-Item -ItemType Directory -Force $sevenZipTarget | Out-Null
foreach ($f in '7z.exe', '7z.dll', 'License.txt') {
    $p = Join-Path $sevenZipSource $f
    if (Test-Path $p) { Copy-Item $p $sevenZipTarget } else { Write-Warning "7-Zip file missing: $p" }
}
if ($Sign) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $env:MAXASOFT_SIGN @(Get-ChildItem $dist -Filter 'MaxaBackup*' | Where-Object Extension -in '.exe', '.dll' | ForEach-Object FullName)
    if ($LASTEXITCODE -ne 0) { throw "Signing failed ($LASTEXITCODE)" }
}
Write-Host "Done: $dist"

# Installer (Inno Setup 7): dist\MaxaBackup-Setup-<version>.exe
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version | Select-Object -First 1
# Inno Setup 7 first; Inno Setup 6 where 7 is not installed.
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
          "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    # $q is a quote and $f the file in the language of Inno Setup.
    $signing = if ($Sign) { '/DSign', ('/Smaxasoft=powershell.exe -NoProfile -ExecutionPolicy Bypass -File $q' + $env:MAXASOFT_SIGN + '$q $f') } else { @() }
    & $iscc /Q @signing "/DAppVersion=$version" "/DDistDir=$dist" "/O$(Join-Path $root 'dist')" (Join-Path $root 'installer\MaxaBackup.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
    $setup = Join-Path $root "dist\MaxaBackup-Setup-$version.exe"
    Write-Host "Installer: $setup"

    # Signature for remote update (tools\MaxaSign): <setup>.sig, with the Maxa Soft update key.
    # The folder with the key: $env:MAXABACKUP_KEY_DIR. Never inside this repository.
    $keyDir = $env:MAXABACKUP_KEY_DIR
    if ($keyDir -and (Test-Path (Join-Path $keyDir 'maxabackup-update-key.pem'))) {
        dotnet run --project (Join-Path $root 'tools\MaxaSign') -c Release -- sign $setup $version $keyDir
        if ($LASTEXITCODE -ne 0) { throw "Signing failed ($LASTEXITCODE)" }
    } else { Write-Warning "No update key (MAXABACKUP_KEY_DIR) - installer NOT signed (it cannot be used for remote update)." }
} else { Write-Warning 'Inno Setup 7 not found - no installer made.' }
