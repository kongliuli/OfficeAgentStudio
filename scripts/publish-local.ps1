# scripts/publish-local.ps1
# Auto-discovers standalone product hosts (ExcelAgent, WordAgent, PdfAgent, PptAgent) when present,
# and gracefully falls back to Studio.Host while the 4-product split is landing.
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$Product = 'all'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir = Join-Path $root 'publish' }

$productSpecs = @(
    @{ Name = 'ExcelAgent'; Port = 5181 },
    @{ Name = 'WordAgent';  Port = 5182 },
    @{ Name = 'PdfAgent';   Port = 5183 },
    @{ Name = 'PptAgent';   Port = 5184 }
)

$standaloneTargets = @()
foreach ($spec in $productSpecs) {
    $candidates = @(
        (Join-Path $root "src/$($spec.Name)/$($spec.Name).csproj"),
        (Join-Path $root "src/Studio.$($spec.Name)/Studio.$($spec.Name).csproj")
    )
    $found = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($found) {
        $asm = [System.IO.Path]::GetFileNameWithoutExtension($found)
        $standaloneTargets += @{
            Name         = $spec.Name
            ProjectPath  = $found
            AssemblyName = $asm
            Port         = $spec.Port
            OutDir       = (Join-Path $OutputDir $spec.Name)
        }
    }
}

$targets = @()
if ($standaloneTargets.Count -gt 0 -and $Product -ne 'Studio.Host') {
    if ($Product -eq 'all') {
        $targets = $standaloneTargets
    } else {
        $targets = $standaloneTargets | Where-Object { $_.Name -ieq $Product }
        if ($targets.Count -eq 0) {
            throw "Product '$Product' not found among standalone hosts."
        }
    }
} else {
    $targets = @(
        @{
            Name         = 'Studio.Host'
            ProjectPath  = (Join-Path $root 'src/Studio.Host/Studio.Host.csproj')
            AssemblyName = 'Studio.Host'
            Port         = 5180
            OutDir       = $OutputDir
        }
    )
}

if (Test-Path -LiteralPath $OutputDir) { Remove-Item -LiteralPath $OutputDir -Recurse -Force }
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

foreach ($t in $targets) {
    New-Item -ItemType Directory -Path $t.OutDir -Force | Out-Null
    Write-Host "Publishing $($t.Name) ($Configuration / $Runtime) -> $($t.OutDir)" -ForegroundColor Cyan

    dotnet publish $t.ProjectPath `
        -c $Configuration `
        -r $Runtime `
        --self-contained false `
        -o $t.OutDir `
        --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $($t.Name) with exit code $LASTEXITCODE" }

    $exeName = if ($Runtime -like 'win-*') { "$($t.AssemblyName).exe" } else { $t.AssemblyName }
    $exePath = Join-Path $t.OutDir $exeName
    if (-not (Test-Path -LiteralPath $exePath)) {
        throw "Publish succeeded but $exeName not found at $exePath"
    }

    $builtinSkills = Join-Path $t.OutDir 'skills/builtin'
    $communitySkills = Join-Path $t.OutDir 'skills/community'
    if (-not (Test-Path -LiteralPath $builtinSkills)) {
        throw "Missing published builtin skills directory: $builtinSkills"
    }
    if (-not (Test-Path -LiteralPath $communitySkills)) {
        throw "Missing published community skills directory: $communitySkills"
    }

    Write-Host "  Host UI  : $exePath --urls http://127.0.0.1:$($t.Port)" -ForegroundColor Green
    Write-Host "  MCP Stdio: $exePath --stdio --endpoint http://127.0.0.1:$($t.Port)" -ForegroundColor Green
}

Write-Host "`nPublished $($targets.Count) target(s) successfully." -ForegroundColor Green
