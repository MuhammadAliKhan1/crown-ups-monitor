# Builds Crown UPS Monitor and its installer.
#   powershell -ExecutionPolicy Bypass -File build.ps1 [-Version 1.0.0] [-NoInstaller]
# Needs the .NET SDK 10 (see global.json) and, for the installer, Inno Setup 6.
param(
  [string]$Version = '1.0.0',
  [switch]$NoInstaller
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Find-Tool([string]$name, [string[]]$candidates) {
  $cmd = Get-Command $name -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }
  foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
  return $null
}

$dotnet = Find-Tool 'dotnet' @("$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe", "$env:ProgramFiles\dotnet\dotnet.exe")
if (-not $dotnet) { throw '.NET SDK not found. Install it from https://dot.net' }

$out = Join-Path $root 'build\app'
if (Test-Path (Join-Path $root 'build')) { Remove-Item (Join-Path $root 'build') -Recurse -Force }

Write-Host "== Building version $Version"
foreach ($proj in 'src\CrownUps.Service\CrownUps.Service.csproj', 'src\CrownUps.Tray\CrownUps.Tray.csproj') {
  & $dotnet publish $proj -c Release -o $out "-p:Version=$Version" --nologo
  if ($LASTEXITCODE -ne 0) { throw "Build failed: $proj" }
}

# Trim files the app does not use, and add licenses.
Get-ChildItem $out -Filter *.pdb | Remove-Item
Remove-Item (Join-Path $out 'Microsoft.Web.WebView2.Wpf.dll') -ErrorAction SilentlyContinue
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $out 'LICENSE.txt')
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $out
$wv = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.web.webview2" -Directory -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1
if ($wv) {
  New-Item -ItemType Directory -Force (Join-Path $out 'licenses') | Out-Null
  Copy-Item (Join-Path $wv.FullName 'LICENSE.txt') (Join-Path $out 'licenses\Microsoft.Web.WebView2-LICENSE.txt')
}
Write-Host "== App files: $out"

if ($NoInstaller) { return }
$iscc = Find-Tool 'ISCC' @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
if (-not $iscc) { throw 'Inno Setup 6 not found (needed for the installer). Install it from https://jrsoftware.org/isinfo.php or use -NoInstaller.' }
& $iscc "/DAppVersion=$Version" /Q (Join-Path $root 'installer\CrownUPS.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
Get-ChildItem (Join-Path $root 'dist') -Filter *.exe | ForEach-Object { Write-Host ("== Installer: {0} ({1:N1} MB)" -f $_.FullName, ($_.Length / 1MB)) }
