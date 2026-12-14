[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$project = Join-Path $repositoryRoot 'src\FlashCheck.App\FlashCheck.App.csproj'
$output = Join-Path $repositoryRoot "artifacts\FlashCheck-$Runtime"

dotnet publish $project `
    --configuration $Configuration `
    --runtime $Runtime `
    --self-contained true `
    --output $output `
    -p:PublishProfile=win-x64

Write-Host "Portable build: $output\FlashCheck.exe"
