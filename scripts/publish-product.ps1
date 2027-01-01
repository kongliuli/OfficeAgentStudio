# scripts/publish-product.ps1
# Shared helper for isolated single-product backend host publishing.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('excel', 'word', 'pdf', 'ppt')]
    [string]$Product,

    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

$productMap = @{
    excel = @{
        Name        = 'ExcelAgent'
        ProjectPath = 'src/Products/ExcelAgent/ExcelAgent.csproj'
        DefaultDir  = 'publish/excel-agent'
        DefaultPort = 5181
        McpRoute    = '/mcp/excel'
    }
    word = @{
        Name        = 'WordAgent'
        ProjectPath = 'src/Products/WordAgent/WordAgent.csproj'
        DefaultDir  = 'publish/word-agent'
        DefaultPort = 5182
        McpRoute    = '/mcp/word'
    }
    pdf = @{
        Name        = 'PdfAgent'
        ProjectPath = 'src/Products/PdfAgent/PdfAgent.csproj'
        DefaultDir  = 'publish/pdf-agent'
        DefaultPort = 5183
        McpRoute    = '/mcp/pdf'
    }
    ppt = @{
        Name        = 'PptAgent'
        ProjectPath = 'src/Products/PptAgent/PptAgent.csproj'
        DefaultDir  = 'publish/ppt-agent'
        DefaultPort = 5184
        McpRoute    = '/mcp/ppt'
    }
}

$spec = $productMap[$Product.ToLowerInvariant()]
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root $spec.DefaultDir
}

$proj = Join-Path $root $spec.ProjectPath
if (-not (Test-Path -LiteralPath $proj)) {
    throw "Product project not found at $proj"
}

if (Test-Path -LiteralPath $OutputDir) {
    Remove-Item -LiteralPath $OutputDir -Recurse -Force
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

$selfContainedArg = if ($SelfContained.IsPresent) { 'true' } else { 'false' }
Write-Host "Publishing $($spec.Name) ($Configuration / $Runtime / self-contained=$selfContainedArg) -> $OutputDir" -ForegroundColor Cyan

dotnet publish $proj `
    -c $Configuration `
    -r $Runtime `
    --self-contained $selfContainedArg `
    -o $OutputDir `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed for $($spec.Name) with exit code $LASTEXITCODE"
}

$isWindowsRid = $Runtime.StartsWith('win', [System.StringComparison]::OrdinalIgnoreCase)
$exeName = if ($isWindowsRid) { "$($spec.Name).exe" } else { $spec.Name }
$exePath = Join-Path $OutputDir $exeName
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Publish succeeded but $exeName not found at $exePath"
}

$skillsDir = Join-Path $OutputDir 'skills/builtin'
if (-not (Test-Path -LiteralPath $skillsDir)) {
    throw "Publish succeeded but builtin skills directory not found at $skillsDir"
}

$defaultUrl = "http://127.0.0.1:$($spec.DefaultPort)"
Write-Host "`nPublished $($spec.Name) successfully:" -ForegroundColor Green
Write-Host "  Host HTTP : $exePath --urls $defaultUrl"
Write-Host "  MCP HTTP  : $defaultUrl$($spec.McpRoute)"
Write-Host "  MCP Stdio : $exePath --stdio --endpoint $defaultUrl"
