# scripts/publish-excel.ps1
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = ''
)

& (Join-Path $PSScriptRoot 'publish-product.ps1') `
    -Product 'excel' `
    -OutputDir $OutputDir `
    -Configuration $Configuration `
    -Runtime $Runtime
exit $LASTEXITCODE
