<#
.SYNOPSIS
    Registers the Revit MCP server (server\build\index.js) in your Claude config.

.PARAMETER Target
    ClaudeCode    user-level config  (~\.claude.json)                      [default]
    ClaudeDesktop                    (%APPDATA%\Claude\claude_desktop_config.json)

.PARAMETER ConfigPath
    Explicit config file to edit (overrides Target's default location).

.PARAMETER Name
    Server name to register (default: revit).

.PARAMETER Build
    Run npm install + build in server\ first.

.NOTES
    A timestamped .bak copy of the config is written before any change.
    Re-running updates the existing entry instead of duplicating it.
#>
param(
    [ValidateSet('ClaudeCode', 'ClaudeDesktop')]
    [string] $Target = 'ClaudeCode',
    [string] $Name = 'revit',
    [string] $ConfigPath,
    [switch] $Build
)

$ErrorActionPreference = 'Stop'
$server = Join-Path $PSScriptRoot 'server'
$entry  = Join-Path $server 'build\index.js'

if ($Build) {
    Push-Location $server
    try { npm install; if ($LASTEXITCODE) { throw 'npm install failed' }
          npm run build; if ($LASTEXITCODE) { throw 'npm run build failed' } }
    finally { Pop-Location }
}
if (-not (Test-Path $entry)) { throw "$entry not found. Run again with -Build." }

$config = if ($ConfigPath) { $ConfigPath } else { switch ($Target) {
    'ClaudeCode'    { Join-Path $env:USERPROFILE '.claude.json' }
    'ClaudeDesktop' {
        $store = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Claude-Data') -Recurse -Filter claude_desktop_config.json -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($store) { $store.FullName } else { Join-Path $env:APPDATA 'Claude\claude_desktop_config.json' }
    }
} }

if (Test-Path $config) {
    $json = Get-Content $config -Raw | ConvertFrom-Json
    $backup = "$config.$(Get-Date -Format yyyyMMdd-HHmmss).bak"
    Copy-Item $config $backup
    Write-Host "Backup: $backup"
} else {
    New-Item -ItemType Directory -Force (Split-Path $config) | Out-Null
    $json = [pscustomobject]@{}
}

if (-not $json.PSObject.Properties['mcpServers']) {
    $json | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{})
}

$def = [pscustomobject]@{ command = 'node'; args = @($entry) }
if ($Target -eq 'ClaudeCode') { $def | Add-Member -NotePropertyName type -NotePropertyValue 'stdio' -PassThru | Out-Null }
$json.mcpServers | Add-Member -NotePropertyName $Name -NotePropertyValue $def -Force

$text = $json | ConvertTo-Json -Depth 50
[System.IO.File]::WriteAllText($config, $text, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Registered '$Name' in $config"
Write-Host "Restart Claude (or run /mcp in Claude Code) to load it."
