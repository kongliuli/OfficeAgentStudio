# scripts/publish-local.ps1
# Supports publishing any single independent product (excel|word|pdf|ppt), all 4 products,
# or auto-falling back to Studio.Host when running on a pre-merge branch.
[CmdletBinding()]
param(
    [ValidateSet('all', 'excel', 'word', 'pdf', 'ppt')]
    [string]$Product = 'all',
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

$productMap = [ordered]@{
    excel = @{ Name = 'ExcelAgent'; Port = 5181; Candidates = @('src/ExcelAgent/ExcelAgent.csproj', 'src/Products/ExcelAgent/ExcelAgent.csproj', 'src/Hosts/ExcelAgent/ExcelAgent.csproj', 'src/Studio.Excel/Studio.Excel.csproj') }
    word  = @{ Name = 'WordAgent';  Port = 5182; Candidates = @('src/WordAgent/WordAgent.csproj',  'src/Products/WordAgent/WordAgent.csproj',  'src/Hosts/WordAgent/WordAgent.csproj',  'src/Studio.Word/Studio.Word.csproj') }
    pdf   = @{ Name = 'PdfAgent';   Port = 5183; Candidates = @('src/PdfAgent/PdfAgent.csproj',    'src/Products/PdfAgent/PdfAgent.csproj',    'src/Hosts/PdfAgent/PdfAgent.csproj',    'src/Studio.Pdf/Studio.Pdf.csproj') }
    ppt   = @{ Name = 'PptAgent';   Port = 5184; Candidates = @('src/PptAgent/PptAgent.csproj',    'src/Products/PptAgent/PptAgent.csproj',    'src/Hosts/PptAgent/PptAgent.csproj',    'src/Studio.Ppt/Studio.Ppt.csproj') }
}

$selectedKeys = if ($Product -eq 'all') { @('excel', 'word', 'pdf', 'ppt') } else { @($Product) }
$legacyProj = Join-Path $root 'src/Studio.Host/Studio.Host.csproj'
$publishedTargets = @{}

foreach ($key in $selectedKeys) {
    $def = $productMap[$key]
    $proj = $null
    $isStandalone = $false
    foreach ($rel in $def.Candidates) {
        $abs = Join-Path $root $rel
        if (Test-Path -LiteralPath $abs) {
            $proj = $abs
            $isStandalone = $true
            break
        }
    }
    if (-not $proj) {
        if (-not (Test-Path -LiteralPath $legacyProj)) {
            throw "Neither standalone project for $($def.Name) nor fallback Studio.Host.csproj was found."
        }
        $proj = $legacyProj
        $isStandalone = $false
    }

    $assemblyName = [System.IO.Path]::GetFileNameWithoutExtension($proj)
    $targetOut = if (-not [string]::IsNullOrWhiteSpace($OutputDir) -and $selectedKeys.Count -eq 1) {
        $OutputDir
    } else {
        $baseOut = if ([string]::IsNullOrWhiteSpace($OutputDir)) { Join-Path $root 'publish' } else { $OutputDir }
        Join-Path $baseOut ($(if ($isStandalone) { $def.Name } else { 'Studio.Host' }))
    }

    $dedupeKey = "$proj::$targetOut"
    if ($publishedTargets.ContainsKey($dedupeKey)) { continue }
    $publishedTargets[$dedupeKey] = $true

    if ($DryRun) {
        Write-Host "[DRY-RUN] Publish $assemblyName ($Configuration / $Runtime) -> $targetOut" -ForegroundColor Yellow
        continue
    }

    if (Test-Path -LiteralPath $targetOut) { Remove-Item -LiteralPath $targetOut -Recurse -Force }
    New-Item -ItemType Directory -Path $targetOut -Force | Out-Null
    Write-Host "Publishing $assemblyName ($Configuration / $Runtime) -> $targetOut" -ForegroundColor Cyan

    dotnet publish $proj `
        -c $Configuration `
        -r $Runtime `
        --self-contained false `
        -o $targetOut `
        --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $assemblyName with exit code $LASTEXITCODE" }

    $exePath = Join-Path $targetOut "$assemblyName.exe"
    $dllPath = Join-Path $targetOut "$assemblyName.dll"
    if (-not (Test-Path -LiteralPath $exePath) -and -not (Test-Path -LiteralPath $dllPath)) {
        throw "Publish succeeded but neither $exePath nor $dllPath was found."
    }

    $skillsDir = Join-Path $targetOut 'skills/builtin'
    if (-not (Test-Path -LiteralPath $skillsDir)) {
        throw "Publish output missing skills/builtin at $skillsDir"
    }

    Write-Host "`nPublished $assemblyName successfully:" -ForegroundColor Green
    Write-Host "  Host UI  : $exePath --urls http://127.0.0.1:$($def.Port)"
    Write-Host "  MCP Stdio: $exePath --stdio --endpoint http://127.0.0.1:$($def.Port)"
}
