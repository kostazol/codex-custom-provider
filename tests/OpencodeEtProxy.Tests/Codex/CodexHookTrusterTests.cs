using OpencodeEtProxy.Codex;

using System.Text.Json;

namespace OpencodeEtProxy.Tests.Codex;

public sealed class CodexHookTrusterTests
{
    [Theory]
    [InlineData("plugin", "userPromptSubmit", "codex-lb-limits@personal", "C:/cache/codex-lb-limits/hooks/hooks.json", "codex-lb-limits@personal:hooks/hooks.json:user_prompt_submit", true)]
    [InlineData("plugin", "UserPromptSubmit", "codex-lb-limits@personal", "", "codex-lb-limits@personal:hooks/hooks.json:user_prompt_submit", true)]
    [InlineData("local", "userPromptSubmit", "", "", "codex-lb-limits@personal:hooks/hooks.json:user_prompt_submit", true)]
    [InlineData("plugin", "userPromptSubmit", "other@personal", "C:/cache/other/hooks/hooks.json", "other@personal:hooks/hooks.json:user_prompt_submit", false)]
    [InlineData("plugin", "sessionStart", "codex-lb-limits@personal", "C:/cache/codex-lb-limits/hooks/hooks.json", "codex-lb-limits@personal:hooks/hooks.json:session_start", false)]
    [InlineData("plugin", "userPromptSubmit", "other-codex-lb-limits@personal", "C:/cache/other-codex-lb-limits/hooks/hooks.json", "other-codex-lb-limits@personal:hooks/hooks.json:user_prompt_submit", false)]
    [InlineData("plugin", "userPromptSubmit", "codex-lb-limits-copy@personal", "C:/cache/codex-lb-limits-copy/hooks/hooks.json", "codex-lb-limits-copy@personal:hooks/hooks.json:user_prompt_submit", false)]
    [InlineData("plugin", "userPromptSubmit", "codex-lb-limits@other", "C:/cache/codex-lb-limits/hooks/hooks.json", "codex-lb-limits@other:hooks/hooks.json:user_prompt_submit", false)]
    [InlineData("plugin", "userPromptSubmit", "codex-lb-limits@other", "C:/cache/codex-lb-limits/hooks/hooks.json", "codex-lb-limits@personal:hooks/hooks.json:user_prompt_submit", false)]
    [InlineData("plugin", "userPromptSubmit", "codex-lb-limits@personal", "C:/cache/codex-lb-limits/hooks/hooks.json", "codex-lb-limits@other:hooks/hooks.json:user_prompt_submit", false)]
    [InlineData("plugin", "userPromptSubmit", "codex-lb-limits@personal", "C:/cache/codex-lb-limits/hooks/other.json", "codex-lb-limits@personal:hooks/other.json:user_prompt_submit", false)]
    public void IdentifiesOwnedHookWithoutDependingOnWindowsCommandText(string source, string eventName, string pluginId, string sourcePath, string key, bool expected)
    {
        Assert.Equal(expected, CodexHookTruster.IsOwnHook(source, eventName, pluginId, sourcePath, key, "codex-lb-limits@personal"));
    }

    [Fact]
    public async Task TrustPendingAsync_SkipsSamePluginNameFromAnotherMarketplaceBeforeOwnedHook()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var profile = Path.Combine(Path.GetTempPath(), "hook-trust-owner-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(profile, "codex-home");
        Directory.CreateDirectory(home);
        const string expectedPluginId = "codex-lb-limits@private";
        var ownedKey = expectedPluginId + ":hooks/hooks.json:user_prompt_submit";
        var hooks = new[]
        {
            new
            {
                key = "codex-lb-limits@personal:hooks/hooks.json:user_prompt_submit",
                currentHash = "foreign-hash",
                trustStatus = "untrusted",
                source = "plugin",
                eventName = "userPromptSubmit",
                pluginId = "codex-lb-limits@personal",
                sourcePath = Path.Combine(profile, "foreign", "hooks", "hooks.json"),
                enabled = true,
                isManaged = false
            },
            new
            {
                key = ownedKey,
                currentHash = "owned-hash",
                trustStatus = "untrusted",
                source = "plugin",
                eventName = "userPromptSubmit",
                pluginId = expectedPluginId,
                sourcePath = Path.Combine(profile, "cache", "private", "hooks", "hooks.json"),
                enabled = true,
                isManaged = false
            }
        };
        File.WriteAllText(Path.Combine(profile, "hooks.json"), JsonSerializer.Serialize(hooks));
        var executable = Path.Combine(profile, "fake-codex.cmd");
        File.WriteAllText(executable, "@echo off\r\n\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0server.ps1\"\r\n");
        File.WriteAllText(Path.Combine(profile, "server.ps1"), """
            $ErrorActionPreference = 'Stop'
            $writes = Join-Path $PSScriptRoot 'writes.jsonl'
            while ($line = [Console]::ReadLine()) {
                $message = $line | ConvertFrom-Json
                if ($null -eq $message.id) {
                    continue
                }

                switch ($message.method) {
                    'initialize' { $result = @{} }
                    'hooks/list' {
                        $hooks = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'hooks.json') -Raw | ConvertFrom-Json
                        if (Test-Path -LiteralPath $writes) {
                            $hooks[1].trustStatus = 'trusted'
                        }

                        $result = @{ data = @(@{ hooks = @($hooks) }) }
                    }
                    'config/value/write' {
                        [IO.File]::AppendAllText($writes, ($message.params | ConvertTo-Json -Compress -Depth 10) + [Environment]::NewLine)
                        $result = @{ status = 'ok' }
                    }
                    default { throw 'Unexpected app-server request.' }
                }

                [Console]::WriteLine((@{ id = $message.id; result = $result } | ConvertTo-Json -Compress -Depth 10))
            }
            """);
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await new CodexHookTruster().TrustPendingAsync(executable, profile, home, expectedPluginId, cancellation.Token);
            var write = Assert.Single(File.ReadAllLines(Path.Combine(profile, "writes.jsonl")));
            using var document = JsonDocument.Parse(write);
            Assert.Equal("hooks.state." + JsonSerializer.Serialize(ownedKey), document.RootElement.GetProperty("keyPath").GetString());
            Assert.Equal("owned-hash", document.RootElement.GetProperty("value").GetProperty("trusted_hash").GetString());
            Assert.Empty(Directory.GetFiles(home));
        }
        finally
        {
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "hook-trust-owner-"), profile);
            Directory.Delete(profile, true);
        }
    }
}
