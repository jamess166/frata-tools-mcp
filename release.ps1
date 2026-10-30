<#
.SYNOPSIS
    Builds everything that goes on the GitHub Releases page into .\dist:
    one add-in zip per Revit year, the Claude Code plugin bundle and the Claude Desktop .mcpb.

.PARAMETER Versions
    Revit years to package (default: 2022-2027).

.PARAMETER SkipTests
    Skip the naming unit tests.

.NOTES
    Unlike deploy.ps1 this does not copy anything into %APPDATA%\Autodesk\Revit\Addins, so Revit can stay open.
    Each zip holds FrataToolsMcpBridge.addin + the FrataToolsMcpBridge folder; users unzip it into
    %APPDATA%\Autodesk\Revit\Addins\<year>\.
#>
param(
    [int[]] $Versions = 2022..2027,
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$name = 'FrataToolsMcpBridge'

if (-not $SkipTests) {
    Write-Host "== Naming tests" -ForegroundColor Cyan
    dotnet test (Join-Path $root 'tests\NamingTests\NamingTests.csproj') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Tests failed; nothing was packaged." }
}

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null

foreach ($year in $Versions) {
    Write-Host "== Bridge for Revit $year" -ForegroundColor Cyan
    $csproj = Join-Path $root "bridge\$name.csproj"
    dotnet build $csproj -c "Release R$($year % 100)" --nologo -v q -p:PostBuildEvent= -p:PublishAddinFiles=false
    if ($LASTEXITCODE -ne 0) { throw "Bridge build failed for Revit $year" }

    $out = Join-Path $root "bridge\bin\Release\$year"
    if (-not (Test-Path $out)) { throw "Expected build output not found: $out" }

    $stage = Join-Path $dist "stage-$year"
    New-Item -ItemType Directory (Join-Path $stage $name) | Out-Null
    Copy-Item (Join-Path $root "bridge\$name.addin") $stage
    Copy-Item (Join-Path $root 'bridge\LICENSE.txt'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $stage
    Copy-Item (Join-Path $out '*.dll') (Join-Path $stage $name)
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath (Join-Path $dist "$name-Revit$year.zip")
    Remove-Item $stage -Recurse -Force
}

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
