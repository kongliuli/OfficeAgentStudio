# scripts/publish-word.ps1
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'publish-product.ps1') `
    -Product 'word' `
    -OutputDir $OutputDir `
    -Configuration $Configuration `
    -Runtime $Runtime `
    -SelfContained:$SelfContained
