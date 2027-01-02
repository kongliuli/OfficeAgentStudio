# scripts/publish-product.ps1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('excel', 'word', 'pdf', 'ppt')]
    [string]$Product,
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = ''
)

$ErrorActionPreference = 'Stop'

$catalog = @{
    excel = @{
        AssemblyName   = 'ExcelAgent'
        ProjectRelPath = 'src/Products/ExcelAgent/ExcelAgent.csproj'
        DefaultOutDir  = 'publish/excel-agent'
        DefaultPort    = 5181
        McpRoute       = '/mcp/excel'
        BuiltinSkills  = @('excel-sheet-organizer', 'excel-formula-and-pivot-analyst')
    }
    word = @{
        AssemblyName   = 'WordAgent'
        ProjectRelPath = 'src/Products/WordAgent/WordAgent.csproj'
        DefaultOutDir  = 'publish/word-agent'
        DefaultPort    = 5182
        McpRoute       = '/mcp/word'
        BuiltinSkills  = @('word-contract-redline', 'word-report-formatter')
    }
    pdf = @{
        AssemblyName   = 'PdfAgent'
        ProjectRelPath = 'src/Products/PdfAgent/PdfAgent.csproj'
        DefaultOutDir  = 'publish/pdf-agent'
        DefaultPort    = 5183
        McpRoute       = '/mcp/pdf'
        BuiltinSkills  = @('pdf-contract-review', 'pdf-deep-analysis')
    }
    ppt = @{
        AssemblyName   = 'PptAgent'
        ProjectRelPath = 'src/Products/PptAgent/PptAgent.csproj'
        DefaultOutDir  = 'publish/ppt-agent'
        DefaultPort    = 5184
        McpRoute       = '/mcp/ppt'
        BuiltinSkills  = @('ppt-deck-builder', 'ppt-polish-and-audit', 'ppt-outline-to-deck')
    }
}

$meta = $catalog[$Product.ToLowerInvariant()]
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

if ([string]::IsNullOrWhiteSpace($Runtime)) {
    $Runtime = if ($IsLinux) { 'linux-x64' } elseif ($IsMacOS) { 'osx-x64' } else { 'win-x64' }
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root $meta.DefaultOutDir
}

$proj = Join-Path $root $meta.ProjectRelPath
if (-not (Test-Path -LiteralPath $proj)) {
    throw "Product project not found: $proj"
}

if (Test-Path -LiteralPath $OutputDir) {
    Remove-Item -LiteralPath $OutputDir -Recurse -Force
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

Write-Host "Publishing $($meta.AssemblyName) ($Configuration / $Runtime) -> $OutputDir" -ForegroundColor Cyan

dotnet publish $proj `
    -c $Configuration `
    -r $Runtime `
    --self-contained false `
    -o $OutputDir `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed for $($meta.AssemblyName) with exit code $LASTEXITCODE"
}

$exeName = if ($Runtime.StartsWith('win-', [System.StringComparison]::OrdinalIgnoreCase)) {
    "$($meta.AssemblyName).exe"
} else {
    $meta.AssemblyName
}
$exePath = Join-Path $OutputDir $exeName
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Publish succeeded but executable not found at $exePath"
}

$builtinDir = Join-Path (Join-Path $OutputDir 'skills') 'builtin'
if (-not (Test-Path -LiteralPath $builtinDir)) {
    throw "Published builtin skills directory missing: $builtinDir"
}

$actualSkills = @(Get-ChildItem -LiteralPath $builtinDir -Directory | Select-Object -ExpandProperty Name | Sort-Object)
$expectedSkills = @($meta.BuiltinSkills | Sort-Object)
if (($actualSkills -join ',') -ne ($expectedSkills -join ',')) {
    throw "Skill isolation check failed for $($meta.AssemblyName). Expected: [$($expectedSkills -join ', ')], Actual: [$($actualSkills -join ', ')]"
}

$communityDir = Join-Path (Join-Path $OutputDir 'skills') 'community'
if (Test-Path -LiteralPath $communityDir) {
    throw "Foreign community skills directory leaked into $($meta.AssemblyName) publish output: $communityDir"
}

$defaultUrl = "http://127.0.0.1:$($meta.DefaultPort)"
Write-Host "`nPublished $($meta.AssemblyName) successfully (isolated skills: $($actualSkills -join ', ')):" -ForegroundColor Green
Write-Host "  Host API : $exePath --urls $defaultUrl"
Write-Host "  MCP HTTP : $defaultUrl$($meta.McpRoute)"
Write-Host "  MCP Stdio: $exePath --stdio --endpoint $defaultUrl$($meta.McpRoute)"
