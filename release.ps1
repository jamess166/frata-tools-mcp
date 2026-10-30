<#
.SYNOPSIS
    Builds everything for the GitHub Releases page into .\dist: the Claude Code plugin bundle and the Claude Desktop .mcpb.

.PARAMETER SkipTests
    Skip the naming unit tests.

.NOTES
    The Revit bridge is no longer released from this repo: it is the Modules\Mcp project of Frata Tools
    (frata-tools-revit) and ships with the Frata Tools installer.
#>
param(
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'

if (-not $SkipTests) {
    Write-Host "== Naming tests" -ForegroundColor Cyan
    dotnet test (Join-Path $root 'tests\NamingTests\NamingTests.csproj') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Tests failed; nothing was packaged." }
}

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null

Write-Host "== Server bundle (Claude Code plugin)" -ForegroundColor Cyan
Push-Location (Join-Path $root 'server')
try {
    if (-not (Test-Path node_modules)) { npm install --no-audit --no-fund; if ($LASTEXITCODE -ne 0) { throw "npm install failed" } }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "TypeScript build failed" }
    npm run bundle
    if ($LASTEXITCODE -ne 0) { throw "Server bundle failed" }

    Write-Host "== Claude Desktop bundle (.mcpb)" -ForegroundColor Cyan
    $stage = Join-Path $dist 'stage-mcpb'
    New-Item -ItemType Directory $stage | Out-Null
    Copy-Item 'build' $stage -Recurse
    Copy-Item 'manifest.json', 'package.json', 'package-lock.json' $stage
    Push-Location $stage
    try {
        npm ci --omit=dev --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
    } finally { Pop-Location }
    npx mcpb pack $stage (Join-Path $dist 'frata-tools-mcp.mcpb')
    if ($LASTEXITCODE -ne 0) { throw "mcpb pack failed" }
    Remove-Item $stage -Recurse -Force
} finally { Pop-Location }

Write-Host "`nReady in $dist :" -ForegroundColor Green
Get-ChildItem $dist | ForEach-Object { '  {0}  ({1:N1} MB)' -f $_.Name, ($_.Length / 1MB) }
Write-Host "Upload these files to the GitHub release. Commit plugin\frata-tools-mcp\server\index.js if it changed."
