param(
    [string]$OutputDirectory,
    [switch]$KeepBuildFiles
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$utilityRoot = $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $utilityRoot '.local/sdk-home'
$env:NUGET_PACKAGES = Join-Path $utilityRoot '.local/nuget/packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $utilityRoot '.local/nuget/http-cache'
$env:NUGET_SCRATCH = Join-Path $utilityRoot '.local/nuget/scratch'
$version = '1.6.15-preview.2'
$executableName = 'CodexCustomProvider.exe'
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $utilityRoot "dist/codex-custom-provider-$version-win-x64"
}

$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputRoot) {
    throw "Output already exists. Use a new -OutputDirectory: $outputRoot"
}

$generatedRoot = Join-Path $utilityRoot '.generated/luna-desktop-setup'
[IO.Directory]::CreateDirectory($generatedRoot) | Out-Null
$workRoot = Join-Path $generatedRoot ('build-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($workRoot) | Out-Null
try {
    $payloadRoot = Join-Path $workRoot 'payload'
    $marketplaceRoot = Join-Path $payloadRoot 'marketplace'
    & (Join-Path $utilityRoot 'desktop-plugin/build.ps1') -OutputDirectory $marketplaceRoot
    if ($LASTEXITCODE -ne 0) {
        throw 'Unable to build the limits plugin.'
    }

    $payloadArchive = Join-Path $workRoot 'payload.zip'
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($payloadArchive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem -LiteralPath $payloadRoot -File -Recurse -Force) {
            $entryName = $file.FullName.Substring($payloadRoot.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entryName, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {
        $archive.Dispose()
    }

    $publishRoot = Join-Path $workRoot 'gui'
    dotnet publish (Join-Path $utilityRoot 'src/LunaDesktopSetup/LunaDesktopSetup.csproj') -c Release -r win-x64 --self-contained false -p:EnableCompressionInSingleFile=false -p:DebugType=embedded "-p:SetupPayloadPath=$payloadArchive" "-p:Version=$version" -o $publishRoot
    if ($LASTEXITCODE -ne 0) {
        throw 'Unable to publish the desktop setup application.'
    }

    [IO.Directory]::CreateDirectory($outputRoot) | Out-Null
    $executable = Join-Path $outputRoot $executableName
    Copy-Item -LiteralPath (Join-Path $publishRoot $executableName) -Destination $executable
    Copy-Item -LiteralPath (Join-Path $utilityRoot 'desktop-plugin/connection.json') -Destination $outputRoot
    Write-Output "Desktop setup ready: $executable"
    Write-Output "SHA256: $((Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash.ToLowerInvariant())"
    if ($KeepBuildFiles) {
        Write-Output "Verification package: $(Join-Path $marketplaceRoot 'plugins/custom-provider-limits')"
        Write-Output "Verification payload: $payloadArchive"
    }
} finally {
    if (-not $KeepBuildFiles) {
        $resolvedWorkRoot = [IO.Path]::GetFullPath($workRoot)
        $expectedParent = [IO.Path]::GetFullPath($generatedRoot).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        if (-not $resolvedWorkRoot.StartsWith($expectedParent, [StringComparison]::OrdinalIgnoreCase) -or ((Get-Item -LiteralPath $resolvedWorkRoot).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected build cleanup target.'
        }

        Remove-Item -LiteralPath $resolvedWorkRoot -Recurse -Force
    }
}
