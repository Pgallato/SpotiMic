<#
.SYNOPSIS
    Compile SpotiMic et crée dist\SpotiMic-Setup-<version>.exe.
.DESCRIPTION
    Nécessite le SDK .NET 11 et Inno Setup 6 (winget install JRSoftware.InnoSetup).
    La version vient de SpotiMic\MacroDeck\manifest.json.
.PARAMETER Dotnet
    Chemin de dotnet.exe, si celui du PATH n'a pas le SDK 11.
.PARAMETER TestBuild
    Crée un installateur « SpotiMic Test » qui ne touche pas à la version installée.
#>
param(
    [string]$Dotnet = 'dotnet',
    [switch]$TestBuild
)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$dist = Join-Path $root 'dist'
$app = Join-Path $dist 'app'

if (-not ((& $Dotnet --list-sdks) -match '^11\.')) {
    throw "SDK .NET 11 introuvable avec '$Dotnet'. Indiquer son chemin avec -Dotnet."
}

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 introuvable : winget install JRSoftware.InnoSetup' }

$version = (Get-Content "$root\SpotiMic\MacroDeck\manifest.json" -Raw -Encoding UTF8 | ConvertFrom-Json).version

# Dossier repris de zéro : aucun fichier d'une ancienne compilation dans l'installateur
if (Test-Path $app) { Remove-Item $app -Recurse -Force }

& $Dotnet publish "$root\SpotiMic" -c Release -r win-x64 --self-contained true -p:Version=$version -o $app
if ($LASTEXITCODE) { throw "Échec de la compilation (code $LASTEXITCODE)." }

$options = @('/Qp', "/DAppVersion=$version", "/DSourceDir=$app", "/O$dist")
if ($TestBuild) { $options += '/DTestBuild' }
& $iscc @options "$PSScriptRoot\SpotiMic.iss"
if ($LASTEXITCODE) { throw "Échec d'Inno Setup (code $LASTEXITCODE)." }

Get-ChildItem $dist -Filter '*-Setup-*.exe' | Select-Object Name, @{ n = 'Mo'; e = { [math]::Round($_.Length / 1MB, 1) } }
