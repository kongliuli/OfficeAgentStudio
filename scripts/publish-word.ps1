# scripts/publish-word.ps1
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = ''
)

& (Join-Path $PSScriptRoot 'publish-product.ps1') `
    -Product 'word' `
    -OutputDir $OutputDir `
    -Configuration $Configuration `
    -Runtime $Runtime
exit $LASTEXITCODE
