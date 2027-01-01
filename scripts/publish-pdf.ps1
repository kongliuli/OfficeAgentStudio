# scripts/publish-pdf.ps1
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'publish-product.ps1') `
    -Product 'pdf' `
    -OutputDir $OutputDir `
    -Configuration $Configuration `
    -Runtime $Runtime `
    -SelfContained:$SelfContained
