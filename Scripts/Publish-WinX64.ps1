[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\DayZUM.V5\DayZUM.V5.csproj'
$output = Join-Path $root 'artifacts\win-x64\publish'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET SDK was not found. Install the .NET 10 SDK on the build PC, then run this script again.'
}
New-Item -ItemType Directory -Path $output -Force | Out-Null
dotnet publish $project -c $Configuration -r win-x64 --self-contained true -o $output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
$exe = Join-Path $output 'DayZ Ultimate Manager V5.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'The expected EXE was not found after publishing.' }
Write-Host "Publish completed: $exe" -ForegroundColor Green
