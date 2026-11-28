param([switch]$ReuseSavedKey)

function Save-CustomProviderProfile {
    param([string]$HomePath, [string]$BaseUrl, [string]$ApiKey)

    $ErrorActionPreference = 'Stop'
    $replaceKey = $PSBoundParameters.ContainsKey('ApiKey')
    if ($replaceKey -and ([string]::IsNullOrWhiteSpace($ApiKey) -or $ApiKey -match '[\s\p{Cc}]')) {
        throw 'Invalid key.'
    }

    $homeDirectory = [IO.Path]::GetFullPath($HomePath)
    $ancestor = [IO.DirectoryInfo]::new($homeDirectory)
    while ($null -ne $ancestor) {
        if ($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Linked profile paths are not supported.'
        }

        $ancestor = $ancestor.Parent
    }

    $configPath = Join-Path $homeDirectory 'config.toml'
    $envPath = Join-Path $homeDirectory '.env'
    if (Test-Path -LiteralPath $homeDirectory) {
        foreach ($item in Get-ChildItem -LiteralPath $homeDirectory -Force) {
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Name -notin @('config.toml', '.env')) {
                throw 'Existing profile content is not owned by this setup.'
            }
        }
    }

    $marker = '# Managed by Custom Provider Limits.'
    $configText = $marker + "`r`n[model_providers.codex-lb]`r`nbase_url = " + (ConvertTo-Json -InputObject $BaseUrl -Compress) + "`r`n"
    if (Test-Path -LiteralPath $configPath) {
        $oldConfig = [IO.File]::ReadAllLines($configPath)
        if ($oldConfig.Length -ne 3 -or $oldConfig[0] -notin @($marker, '# Managed by Luna Limits.') -or $oldConfig[1] -ne '[model_providers.codex-lb]' -or $oldConfig[2] -notmatch '^base_url = "[^"\r\n]+"$') {
            throw 'Existing profile content is not owned by this setup.'
        }
    }

    if (Test-Path -LiteralPath $envPath) {
        $oldEnv = [IO.File]::ReadAllLines($envPath)
        if ($oldEnv.Length -ne 2 -or $oldEnv[0] -notin @($marker, '# Managed by Luna Limits.') -or -not $oldEnv[1].StartsWith('CODEXLB_API_KEY="')) {
            throw 'Existing credential file is not owned by this setup.'
        }
    } elseif (-not $replaceKey) {
        throw 'No saved key is available in this profile.'
    }

    [IO.Directory]::CreateDirectory($homeDirectory) | Out-Null
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
    $permissions = [Security.AccessControl.DirectorySecurity]::new()
    $permissions.SetAccessRuleProtection($true, $false)
    foreach ($identity in @($user, $system)) {
        $rule = [Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $permissions.AddAccessRule($rule)
    }

    [IO.Directory]::SetAccessControl($homeDirectory, $permissions)
    $files = [ordered]@{ $configPath = $configText }
    if ($replaceKey) {
        $escapedKey = $ApiKey.Replace('\', '\\').Replace('"', '\"').Replace('$', '\$')
        $files[$envPath] = $marker + "`r`nCODEXLB_API_KEY=""" + $escapedKey + """`r`n"
    }

    foreach ($entry in $files.GetEnumerator()) {
        $temporaryPath = $entry.Key + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
        try {
            [IO.File]::WriteAllText($temporaryPath, $entry.Value, [Text.UTF8Encoding]::new($false))
            if (Test-Path -LiteralPath $entry.Key) {
                $filePermissions = [Security.AccessControl.FileSecurity]::new()
                $filePermissions.SetAccessRuleProtection($true, $false)
                foreach ($identity in @($user, $system)) {
                    $filePermissions.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'Allow'))
                }

                [IO.File]::SetAccessControl($entry.Key, $filePermissions)
                [IO.File]::Replace($temporaryPath, $entry.Key, [System.Management.Automation.Language.NullString]::Value)
            } else {
                [IO.File]::Move($temporaryPath, $entry.Key)
            }
        } finally {
            if (Test-Path -LiteralPath $temporaryPath) {
                Remove-Item -LiteralPath $temporaryPath -Force
            }
        }
    }
}

function Invoke-CustomProviderSetup {
    param([switch]$ReuseSavedKey)

    $ErrorActionPreference = 'Stop'
    $baseUrl = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'connection.json') -Raw | ConvertFrom-Json).baseUrl
    if ([string]::IsNullOrWhiteSpace($baseUrl)) {
        throw 'Укажите адрес сервера в поле baseUrl файла connection.json.'
    }

    $homePath = Join-Path $env:LOCALAPPDATA 'OpencodeEtProxy\LunaLimits\codex-home'
    $usageExecutable = Join-Path $PSScriptRoot 'bin\OpencodeEtProxy.exe'
    $previousKey = [Environment]::GetEnvironmentVariable('CODEXLB_API_KEY', 'Process')
    $secret = $null
    $key = $null
    $pointer = [IntPtr]::Zero
    $failure = 'Не удалось проверить подключение к провайдеру. Проверьте ключ и доступность сервера.'
    try {
        $Host.UI.RawUI.WindowTitle = 'Custom Provider Limits — локальный ввод ключа'
        Write-Host 'Настройка плагина «Custom Provider Limits»'
        Write-Host "Сервер $baseUrl"
        Write-Host 'Ключ будет сохранён в отдельной папке плагина.'
        if ($ReuseSavedKey) {
            $failure = 'Не удалось обновить адрес сохранённых настроек провайдера. Проверьте папку настроек.'
            Save-CustomProviderProfile -HomePath $homePath -BaseUrl $baseUrl
            $failure = 'Адрес провайдера обновлён. Не удалось прочитать лимиты с сохранённым ключом. Повторите проверку позже.'
            [Environment]::SetEnvironmentVariable('CODEXLB_API_KEY', $null, 'Process')
            Write-Host 'Используем сохранённый ключ плагина.'
        } else {
            Write-Host 'Ввод скрыт. Вставьте ключ и нажмите Enter.'
            $secret = Read-Host -Prompt 'Ключ провайдера' -AsSecureString
            $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
            $key = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
            if ([string]::IsNullOrWhiteSpace($key) -or $key -match '[\s\p{Cc}]') {
                throw 'Invalid key.'
            }

            [Environment]::SetEnvironmentVariable('CODEXLB_API_KEY', $key, 'Process')
        }

        Write-Host 'Проверяем чтение лимитов…'
        $usageArguments = @('usage', '--client', 'codex', '--json', '--no-prompt', '--url', $baseUrl)
        if ($ReuseSavedKey) {
            $usageArguments += @('--codex-home', $homePath)
        }

        $output = & $usageExecutable @usageArguments 2>$null
        if ($LASTEXITCODE -ne 0) {
            throw 'Usage check failed.'
        }

        $null = ($output -join "`n") | ConvertFrom-Json
        if (-not $ReuseSavedKey) {
            $failure = 'Не удалось сохранить отдельные настройки провайдера. Проверьте права на папку или обратитесь за помощью.'
            Save-CustomProviderProfile -HomePath $homePath -BaseUrl $baseUrl -ApiKey $key
        }
        Write-Host 'Готово. Ключ проверен и сохранён для плагина.' -ForegroundColor Green
        Write-Host 'В плагине нажмите «Обновить».'
    } catch {
        Write-Host $failure -ForegroundColor Red
    } finally {
        [Environment]::SetEnvironmentVariable('CODEXLB_API_KEY', $previousKey, 'Process')
        if ($pointer -ne [IntPtr]::Zero) {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
        }

        $key = $null
        if ($null -ne $secret) {
            $secret.Dispose()
        }
    }

    Read-Host -Prompt 'Нажмите Enter, чтобы закрыть окно' | Out-Null
}

if ($MyInvocation.InvocationName -ne '.') {
    Invoke-CustomProviderSetup -ReuseSavedKey:$ReuseSavedKey
}
