$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
$binary = Join-Path $PSScriptRoot '..\bin\OpencodeEtProxy.exe'
& $binary usage --no-prompt --client codex --summary
exit $LASTEXITCODE
