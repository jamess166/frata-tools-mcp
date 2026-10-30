<#
.SYNOPSIS
    Builds the MCP server and deploys the Revit bridge to every Revit version installed on this machine.

.PARAMETER Versions
    Revit years to deploy (default: every "C:\Program Files\Autodesk\Revit <year>" found).

.PARAMETER SkipTests
    Skip the naming unit tests.

.NOTES
    Close Revit first: it locks the bridge DLLs while it runs.
#>
param(
    [int[]] $Versions,
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

if (Get-Process Revit -ErrorAction SilentlyContinue) {
    throw "Revit is running and locks the bridge DLLs. Close it and run this again."
}

if (-not $Versions) {
    $Versions = Get-ChildItem 'C:\Program Files\Autodesk' -Directory -Filter 'Revit 20*' |
        ForEach-Object { [int]($_.Name -replace '\D', '') } | Sort-Object
}
if (-not $Versions) { throw "No Revit installation found under C:\Program Files\Autodesk." }

if (-not $SkipTests) {
    Write-Host "== Naming tests" -ForegroundColor Cyan
    dotnet test (Join-Path $root 'tests\NamingTests\NamingTests.csproj') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Tests failed; nothing was deployed." }
}

Write-Host "== MCP server" -ForegroundColor Cyan
Push-Location (Join-Path $root 'server')
try {
    if (-not (Test-Path node_modules)) { npm install --no-audit --no-fund; if ($LASTEXITCODE -ne 0) { throw "npm install failed" } }
    npx tsc
    if ($LASTEXITCODE -ne 0) { throw "TypeScript build failed" }
} finally { Pop-Location }

foreach ($year in $Versions) {
    Write-Host "== Bridge for Revit $year" -ForegroundColor Cyan
    dotnet build (Join-Path $root 'bridge\FrataToolsMcpBridge.csproj') -c "Debug R$($year % 100)" --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Bridge build failed for Revit $year" }
}

Write-Host "`nDeployed for Revit $($Versions -join ', '). Restart Revit and Claude Desktop to load the changes." -ForegroundColor Green
