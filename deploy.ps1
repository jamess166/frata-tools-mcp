<#
.SYNOPSIS
    Builds the MCP server and deploys Frata Tools (which hosts the Revit bridge, Modules\Mcp) to every Revit version installed on this machine.

.PARAMETER Versions
    Revit years to deploy (default: every "C:\Program Files\Autodesk\Revit <year>" found).

.PARAMETER SkipTests
    Skip the naming unit tests.

.NOTES
    Close Revit first: it locks the add-in DLLs while it runs.
#>
param(
    [int[]] $Versions,
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

if (Get-Process Revit -ErrorAction SilentlyContinue) {
    throw "Revit is running and locks the add-in DLLs. Close it and run this again."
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

# The bridge is the Modules\Mcp project of the Frata Tools Revit repo; building FrataTools deploys it with the other add-ins.
$frataTools = Join-Path $root '..rata-tools-revitrata-tools-revit\FrataTools\FrataTools.csproj'
if (-not (Test-Path $frataTools)) { throw "FrataTools.csproj not found at $frataTools" }
foreach ($year in $Versions) {
    Write-Host "== Frata Tools (with MCP bridge) for Revit $year" -ForegroundColor Cyan
    dotnet build $frataTools -c "Debug R$($year % 100)" --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Frata Tools build failed for Revit $year" }
}

Write-Host "`nDeployed for Revit $($Versions -join ', '). Restart Revit and Claude Desktop to load the changes." -ForegroundColor Green
