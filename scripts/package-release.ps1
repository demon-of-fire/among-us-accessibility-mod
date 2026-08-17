param(
    [string]$Source = (Join-Path $PSScriptRoot '..\releases'),
    [string]$Output = (Join-Path $PSScriptRoot '..\dist\AmongUsAccessibilityMod.zip')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$sourcePath = Resolve-Path -LiteralPath $Source
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$outputDirectory = Split-Path -Parent $outputPath

if (-not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory | Out-Null
}

if (Test-Path -LiteralPath $outputPath) {
    Remove-Item -LiteralPath $outputPath -Force
}

[System.IO.Compression.ZipFile]::CreateFromDirectory($sourcePath, $outputPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host "Created $outputPath"
