# scripts/publish-ppt.ps1
[CmdletBinding()]
param(
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'publish-product.ps1') `
    -Product 'ppt' `
    -OutputDir $OutputDir `
    -Configuration $Configuration `
    -Runtime $Runtime `
    -SelfContained:$SelfContained
