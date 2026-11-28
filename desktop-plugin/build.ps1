param([string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$sourceRoot = $PSScriptRoot
$utilityRoot = Split-Path -Parent $sourceRoot
$env:DOTNET_CLI_HOME = Join-Path $utilityRoot '.local/sdk-home'
$env:NUGET_PACKAGES = Join-Path $utilityRoot '.local/nuget/packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $utilityRoot '.local/nuget/http-cache'
$env:NUGET_SCRATCH = Join-Path $utilityRoot '.local/nuget/scratch'
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $utilityRoot 'dist/custom-provider-limits'
}

$marketplaceRoot = [IO.Path]::GetFullPath($OutputDirectory)
$pluginRoot = Join-Path $marketplaceRoot 'plugins/custom-provider-limits'
if (Test-Path -LiteralPath $marketplaceRoot) {
    throw "Output already exists. Use a new -OutputDirectory: $marketplaceRoot"
}

New-Item -ItemType Directory -Path $pluginRoot -Force | Out-Null
foreach ($name in @('plugin.json', 'mcp.json', 'assets', 'ui', 'connection.json', 'configure.ps1', 'README.md')) {
    Copy-Item -LiteralPath (Join-Path $sourceRoot $name) -Destination $pluginRoot -Recurse
}

$mcpPath = Join-Path $pluginRoot 'mcp.json'
$mcp = Get-Content -LiteralPath $mcpPath -Raw | ConvertFrom-Json
$windowsRoot = [Environment]::GetFolderPath('Windows')
$runtimePath = '${PLUGIN_ROOT}/bin;' + [Environment]::SystemDirectory + ';' + $windowsRoot
$mcp.mcpServers.'custom-provider-limits' | Add-Member -NotePropertyName env -NotePropertyValue @{ PATH = $runtimePath } -Force
[IO.File]::WriteAllText($mcpPath, ($mcp | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))

$catalogDirectory = Join-Path $marketplaceRoot '.agents/plugins'
New-Item -ItemType Directory -Path $catalogDirectory -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $sourceRoot 'marketplace.json') -Destination (Join-Path $catalogDirectory 'marketplace.json')
dotnet publish (Join-Path $utilityRoot 'src/LunaUsageWorker/LunaUsageWorker.csproj') -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=false -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o (Join-Path $pluginRoot 'bin')
if ($LASTEXITCODE -ne 0) {
    throw 'Unable to publish the usage executable.'
}

Write-Output "Marketplace ready: $marketplaceRoot"
