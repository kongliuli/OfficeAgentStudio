# scripts/publish-local.ps1
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir = Join-Path $root 'publish' }
$proj = Join-Path $root 'src/Studio.Host/Studio.Host.csproj'

if (Test-Path -LiteralPath $OutputDir) { Remove-Item -LiteralPath $OutputDir -Recurse -Force }
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
Write-Host "Publishing Studio.Host ($Configuration / $Runtime) -> $OutputDir" -ForegroundColor Cyan

dotnet publish $proj `
    -c $Configuration `
    -r $Runtime `
    --self-contained false `
    -o $OutputDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exePath = Join-Path $OutputDir 'Studio.Host.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Publish succeeded but Studio.Host.exe not found at $exePath"
}

Write-Host "`nPublished successfully:" -ForegroundColor Green
Write-Host "  Host UI : $exePath --urls http://127.0.0.1:5180"
Write-Host "  MCP Stdio: $exePath --stdio --endpoint http://127.0.0.1:5180"
