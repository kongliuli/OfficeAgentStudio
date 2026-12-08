# scripts/publish-local.ps1
[CmdletBinding()]
param(
    [string]$OutputDir = 'V:\熔铸源码仓\02-源码仓\OfficeAgentStudio\publish',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$env:PATH = "C:\Program Files\dotnet;C:\Program Files\Git\cmd;$env:PATH"

$proj = 'V:\熔铸源码仓\02-源码仓\OfficeAgentStudio\src\Studio.Host\Studio.Host.csproj'

Write-Host "Publishing Studio.Host ($Configuration / $Runtime) -> $OutputDir" -ForegroundColor Cyan
dotnet publish $proj `
    -c $Configuration `
    -r $Runtime `
    --self-contained false `
    -o $OutputDir `
    --nologo

$exePath = Join-Path $OutputDir 'Studio.Host.exe'
if (-not (Test-Path $exePath)) {
    throw "Publish succeeded but Studio.Host.exe not found at $exePath"
}

Write-Host "`nPublished successfully:" -ForegroundColor Green
Write-Host "  Host UI : $exePath --urls http://localhost:5080"
Write-Host "  MCP Stdio: $exePath --stdio --endpoint http://localhost:5080"
