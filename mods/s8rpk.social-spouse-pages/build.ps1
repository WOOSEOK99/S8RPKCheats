$ErrorActionPreference = 'Stop'
$sdk = Join-Path (Split-Path -Parent $PSScriptRoot) 'S8.Scripting.dll'
if (!(Test-Path -LiteralPath $sdk -PathType Leaf)) { throw "Copy the game's scripts/S8.Scripting.dll to $sdk" }
if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET 10 SDK is required (dotnet not found).' }
$project = Join-Path $PSScriptRoot 'S8SocialSpousePages.csproj'
& dotnet build $project -c Release
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$out = Join-Path $PSScriptRoot 'bin/Release/net10.0'
$stage = Join-Path $PSScriptRoot 'dist/s8rpk.social-spouse-pages'
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item -LiteralPath (Join-Path $out 'S8SocialSpousePages.dll') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'mod.json') -Destination $stage -Force
Write-Host "Copy $stage to the game's scripts/mods directory."
