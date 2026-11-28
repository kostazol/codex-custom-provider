$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding

try {
    $inputObject = [Console]::In.ReadToEnd() | ConvertFrom-Json
    if ($inputObject.hook_event_name -ne 'UserPromptSubmit') { exit 0 }
    $promptText = ([string]$inputObject.prompt).Trim()
    # Desktop serializes the plugin chip as a Markdown link in the submitted text.
    # Accept the chip alone or its default prompt, without intercepting other requests.
    $pluginMention = '\A\s*\[(?:\\.|[^\]\\\r\n])+\]\(plugin://__PLUGIN_ID__\)(?:\s+/?codex-lb-limits)?\s*\z'
    if ($promptText -notin @('codex-lb-limits', '/codex-lb-limits') -and $promptText -notmatch $pluginMention) { exit 0 }

    $binary = Join-Path $PSScriptRoot '..\bin\OpencodeEtProxy.exe'
    $result = & $binary usage --no-prompt --client codex --summary --codex-home __CODEX_HOME__ --url __ENDPOINT__ 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        $result = 'Не удалось проверить лимит. Попробуйте позже или обратитесь к администратору.'
    }
    $result = $result.Trim()
    if (-not $result) { $result = 'Данные о вашем лимите недоступны.' }
    @{ decision = 'block'; reason = $result; systemMessage = $result } | ConvertTo-Json -Compress -Depth 3
} catch {
    $errorText = 'Не удалось запустить проверку лимита. Обратитесь к администратору.'
    @{ decision = 'block'; reason = $errorText; systemMessage = $errorText } | ConvertTo-Json -Compress -Depth 3
}
