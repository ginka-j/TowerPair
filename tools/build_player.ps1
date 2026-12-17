# Build outside the game. This script never installs or starts anything in Steam.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Game,
    [Parameter(Mandatory = $true)][string]$Api,
    [string]$Dotnet = 'dotnet',
    [switch]$Lite
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Runtime = Join-Path $Game 'data_sts2_windows_x86_64'
$Assembly = Join-Path $Runtime 'sts2.dll'
$Expected = 'ddceb87905b6096deb7be975922e24a53992453675df26df545b1c46b1826c5d'
if ((Get-FileHash -LiteralPath $Assembly -Algorithm SHA256).Hash.ToLowerInvariant() -ne $Expected) {
    throw 'This release targets the Windows game v0.114.0 only.'
}
if (-not (Test-Path -LiteralPath $Api -PathType Leaf)) { throw 'Provide the compile-only publicized reference to sts2.dll.' }
$env:DOTNET_CLI_HOME = Join-Path $Root '.cache/sdk'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$Project = Join-Path $Root 'PlayerMod/PlayerMod.csproj'
$Flavor = if ($Lite) { 'Release' } else { 'Full' }
$Network = if ($Lite) { 'false' } else { 'true' }
& $Dotnet build $Project -c Release --nologo --disable-build-servers '-m:2' '-p:NuGetAudit=false' '-p:UseSharedCompilation=false' '-v:q' "-p:WithNetwork=$Network" "-p:Runtime=$Runtime" "-p:Api=$Api"
if ($LASTEXITCODE -ne 0) { throw 'Player build failed' }
Get-FileHash -LiteralPath (Join-Path $Root "PlayerMod/bin/$Flavor/net9.0/TowerPair.dll") -Algorithm SHA256
