using System.Text.Json.Nodes;
using System.Text.Json;

namespace OpencodeEtProxy.Codex;

public interface ICodexHookTruster
{
    Task TrustPendingAsync(string codexExecutable, string profile, string codexHome, string expectedPluginId, CancellationToken cancellationToken);
}

public sealed class CodexHookTruster : ICodexHookTruster
{
    public async Task TrustPendingAsync(string codexExecutable, string profile, string codexHome, string expectedPluginId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        try
        {
            using (var server = await CodexAppServer.StartAsync(codexExecutable, profile, codexHome, timeout.Token))
            {
                var hooks = await ListHooksAsync(server, profile, timeout.Token);
                var hook = RequireOwnHook(hooks, expectedPluginId);
                if (!hook.Managed && hook.TrustStatus is "untrusted" or "modified")
                {
                    if (string.IsNullOrWhiteSpace(hook.Key) || string.IsNullOrWhiteSpace(hook.CurrentHash))
                    {
                        throw new InvalidOperationException("Codex не вернул идентификатор или хеш ожидающего хука.");
                    }

                    // Write a single quoted TOML key, preserving every other hook's trust state.
                    var result = await server.RequestAsync("config/value/write", 3, new JsonObject
                    {
                        ["keyPath"] = "hooks.state." + JsonSerializer.Serialize(hook.Key),
                        ["value"] = new JsonObject { ["trusted_hash"] = hook.CurrentHash },
                        ["mergeStrategy"] = "upsert"
                    }, timeout.Token);
                    if ((string?)result["status"] != "ok")
                    {
                        throw new InvalidOperationException("Codex не сохранил доверие к хукам.");
                    }
                }
            }

            // A fresh process must see the persisted trust, not just an in-memory result.
            using var verifier = await CodexAppServer.StartAsync(codexExecutable, profile, codexHome, timeout.Token);
            var verified = await ListHooksAsync(verifier, profile, timeout.Token);
            if (RequireOwnHook(verified, expectedPluginId).TrustStatus != "trusted")
            {
                throw new InvalidOperationException("Хук codex-lb установлен, но Codex не считает его доверенным.");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Codex не подтвердил доверие к хуку за 60 секунд.");
        }
    }

    private static HookInfo RequireOwnHook(IReadOnlyList<HookInfo> hooks, string expectedPluginId)
    {
        // On Windows Codex may report commandWindows (an encoded PowerShell command)
        // instead of the portable command. Identify our hook by its plugin origin and
        // hook file rather than by the shell command's text.
        var hook = hooks.FirstOrDefault(item => IsOwnHook(item.Source, item.EventName, item.PluginId, item.SourcePath, item.Key, expectedPluginId));
        if (hook is null)
        {
            throw new CodexHookException(CodexHookFailure.NotLoaded);
        }

        if (!hook.Enabled)
        {
            throw new CodexHookException(CodexHookFailure.Disabled);
        }

        return hook;
    }

    internal static bool IsOwnHook(string source, string eventName, string pluginId, string sourcePath, string key, string expectedPluginId)
    {
        var matchesKey = key.StartsWith(expectedPluginId + ":hooks/hooks.json:", StringComparison.Ordinal);
        var matchesPlugin = pluginId.Length == 0 ? matchesKey : pluginId.Equals(expectedPluginId, StringComparison.Ordinal);
        var normalizedPath = sourcePath.Replace('\\', '/');
        var matchesPath = normalizedPath.Equals("hooks/hooks.json", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.EndsWith("/hooks/hooks.json", StringComparison.OrdinalIgnoreCase) || matchesKey;
        return eventName.Equals("userPromptSubmit", StringComparison.OrdinalIgnoreCase) &&
            (source.Equals("plugin", StringComparison.OrdinalIgnoreCase) || matchesKey) &&
            matchesPlugin && (key.Length == 0 || matchesKey) && matchesPath;
    }

    private static async Task<List<HookInfo>> ListHooksAsync(CodexAppServer server, string profile, CancellationToken cancellationToken)
    {
        var result = await server.RequestAsync("hooks/list", 2, new JsonObject
        {
            ["cwds"] = new JsonArray(profile)
        }, cancellationToken);
        var data = result["data"] as JsonArray ?? throw new InvalidOperationException("Codex не вернул список хуков.");
        var hooks = new List<HookInfo>();
        foreach (var entry in data)
        {
            if (entry?["hooks"] is not JsonArray items) continue;
            foreach (var item in items)
            {
                if (item is null) continue;
                hooks.Add(new HookInfo(
                    (string?)item["key"] ?? "",
                    (string?)item["currentHash"] ?? "",
                    (string?)item["trustStatus"] ?? "",
                    (string?)item["source"] ?? "",
                    (string?)item["eventName"] ?? "",
                    (string?)item["command"] ?? "",
                    (string?)item["pluginId"] ?? "",
                    (string?)item["sourcePath"] ?? "",
                    (bool?)item["enabled"] ?? false,
                    (bool?)item["isManaged"] ?? false));
            }
        }

        return hooks;
    }

    private sealed record HookInfo(string Key, string CurrentHash, string TrustStatus, string Source, string EventName,
        string Command, string PluginId, string SourcePath, bool Enabled, bool Managed);

}
