param([Parameter(Mandatory=$true)][string]$GameDir)
$ErrorActionPreference = 'Stop'
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
if (!(Test-Path -LiteralPath (Join-Path $GameDir 'scripts/S8.Scripting.dll'))) { throw 'scripts/S8.Scripting.dll not found' }
$project = Join-Path $PSScriptRoot 'S8FamilyInfo.csproj'
& dotnet build $project -c Release "-p:GameDir=$GameDir"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$out = Join-Path $PSScriptRoot 'bin/Release/net10.0'
$stage = Join-Path $PSScriptRoot 'dist/s8rpk.family-info'
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item -LiteralPath (Join-Path $out 'S8FamilyInfo.dll') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'mod.json') -Destination $stage -Force
Write-Host "Copy $stage to the game's scripts/mods directory."
