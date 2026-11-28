using System.Diagnostics;
using OpencodeEtProxy.Codex;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using OpencodeEtProxy.CodexLb;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpencodeEtProxy.Tests.Codex;

[Collection("Codex environment")]
public sealed class CodexHookTrusterIntegrationTests
{
    [CodexIntegrationFact]
    public async Task RealCodexCli_InstallsAndTrustsPluginInIsolatedProfile()
    {
        var cli = Environment.GetEnvironmentVariable("CODEX_HOOK_TEST_CLI");
        var binary = Environment.GetEnvironmentVariable("CODEX_HOOK_TEST_INSTALLER");
        var root = Environment.GetEnvironmentVariable("CODEX_HOOK_TEST_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(cli) || string.IsNullOrWhiteSpace(binary) || string.IsNullOrWhiteSpace(root));

        var fixture = Path.Combine(root, "c-" + Guid.NewGuid().ToString("N")[..8]);
        var profile = Path.Combine(fixture, "p '");
        var home = Path.Combine(fixture, "h '");
        await using var upstream = new UsageEndpoint();
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "hooks.json"), """{"hooks":{"UserPromptSubmit":[{"hooks":[{"type":"command","command":"cmd /c exit 0"}]}]}}""");
        File.WriteAllText(Path.Combine(home, "config.toml"), new CodexConfigEditor().Apply("[hooks.state.\"other-hook\"]\ntrusted_hash = \"preserve-me\"\n", new CodexLbConnection(upstream.Endpoint.ToString()).CodexBaseUri, "gpt-5.6-terra").Replace("supports_websockets = true", "supports_websockets = false", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(home, ".env"), new CodexEnvEditor().Apply("", "synthetic-integration-key"));
        var downloadedBinary = Path.Combine(fixture, "OpencodeEtProxy.exe");
        File.Copy(binary, downloadedBinary);
        var installer = new CodexPluginInstaller(profile, downloadedBinary, cliCandidates: [cli]);
        var completed = false;
        try
        {
            await installer.InstallAsync(home, upstream.Endpoint, CancellationToken.None);
            Assert.True(File.Exists(Path.Combine(installer.PluginDirectory, "hooks", "hooks.json")));
            var configPath = Path.Combine(home, "config.toml");
            var config = File.ReadAllText(configPath);
            Assert.Contains("codex-lb-limits@personal:hooks/hooks.json", config);
            Assert.DoesNotContain("[hooks.state.\"hooks.json:user_prompt_submit", config);
            Assert.Contains("preserve-me", config);
            // The unrelated untrusted hook stays untrusted. Remove it from this fixture
            // before invoking a turn, since Codex otherwise blocks for its trust review.
            File.Delete(Path.Combine(home, "hooks.json"));
            await installer.InstallAsync(home, upstream.Endpoint, CancellationToken.None);
            File.Delete(downloadedBinary);
            var limitsScript = await RunCodexAsync("powershell.exe", home, profile, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(installer.PluginDirectory, "scripts", "limits.ps1")]);
            Assert.True(limitsScript.ExitCode == 0, limitsScript.Output);
            var reset = new DateTimeOffset(2026, 9, 30, 7, 37, 47, TimeSpan.Zero).ToLocalTime();
            var expectedSummary = $"Использовано: 40% из 100%.{Environment.NewLine}Сброс: {reset.ToString("dd.MM.yyyy 'в' HH:mm", System.Globalization.CultureInfo.InvariantCulture)} (время компьютера).";
            Assert.Equal(expectedSummary, limitsScript.Output.Trim());
            var directHook = await RunCodexAsync("powershell.exe", home, profile, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(installer.PluginDirectory, "hooks", "usage-hook.ps1")], JsonSerializer.Serialize(new { hook_event_name = "UserPromptSubmit", prompt = "codex-lb-limits" }));
            using var hookResult = JsonDocument.Parse(directHook.Output);
            Assert.Equal("block", hookResult.RootElement.GetProperty("decision").GetString());
            var reason = hookResult.RootElement.GetProperty("reason").GetString();
            Assert.Equal(expectedSummary, reason);
            Assert.Equal(reason, hookResult.RootElement.GetProperty("systemMessage").GetString());
            upstream.Requests.Clear();
            upstream.Credentials.Clear();
            var login = await RunCodexAsync(cli, home, profile, ["login", "--with-api-key"], "sk-" + new string('t', 48));
            Assert.Equal(0, login.ExitCode);
            var invocation = await RunCodexAsync(cli, home, profile, ["exec", "--json", "--skip-git-repo-check", "-C", profile, "codex-lb-limits"]);
            var completedTurn = invocation.Output.Split('\n').First(line => line.StartsWith("{\"type\":\"turn.completed\"", StringComparison.Ordinal));
            using var turn = JsonDocument.Parse(completedTurn);
            Assert.All(turn.RootElement.GetProperty("usage").EnumerateObject(), counter => Assert.Equal(0, counter.Value.GetInt64()));
            Assert.True(upstream.Requests.SequenceEqual(["GET /tenant/v1/usage HTTP/1.1"]), invocation.Output + "\nRequests: " + string.Join(", ", upstream.Requests));
            Assert.Equal(["Bearer synthetic-integration-key"], upstream.Credentials);

            // Desktop submits the plugin chip as a Markdown mention in text,
            // with the corresponding structured mention alongside it.
            var mentionNotifications = await RunPluginMentionViaAppServerAsync(cli, home, profile);
            var mentionHook = Assert.Single(mentionNotifications, item => (string?)item["method"] == "hook/completed");
            Assert.Equal("blocked", (string?)mentionHook["params"]!["run"]!["status"]);
            Assert.Contains(mentionHook["params"]!["run"]!["entries"]!.AsArray(), entry => ((string?)entry!["text"])?.Contains("Использовано: 40% из 100%.", StringComparison.Ordinal) == true);
            Assert.DoesNotContain(mentionNotifications, item => (string?)item["method"] == "error");
            Assert.Equal(2, upstream.Requests.Count);
            Assert.All(upstream.Requests, request => Assert.Equal("GET /tenant/v1/usage HTTP/1.1", request));
            Assert.All(upstream.Credentials, credential => Assert.Equal("Bearer synthetic-integration-key", credential));

            upstream.Status = 401;
            var failure = await RunCodexAsync(cli, home, profile, ["exec", "--skip-git-repo-check", "-C", profile, "/codex-lb-limits"]);
            Assert.Contains("hook: UserPromptSubmit Blocked", failure.Output);
            Assert.Equal(3, upstream.Requests.Count);
            Assert.All(upstream.Requests, request => Assert.Equal("GET /tenant/v1/usage HTTP/1.1", request));
            await installer.UninstallAsync(home, CancellationToken.None);
            Assert.False(Directory.Exists(installer.PluginDirectory));
            config = File.ReadAllText(configPath);
            Assert.DoesNotContain("codex-lb-limits@personal:hooks/hooks.json", config);
            Assert.Contains("preserve-me", config);
            completed = true;
        }
        finally
        {
            if (completed)
            {
                try
                {
                    foreach (var file in Directory.GetFiles(fixture, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(fixture, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task<List<JsonNode>> RunPluginMentionViaAppServerAsync(string cli, string home, string profile)
    {
        var start = new ProcessStartInfo(cli)
        {
            WorkingDirectory = profile,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "app-server", "--stdio" }
        };
        start.Environment["CODEX_HOME"] = home;
        start.Environment["HOME"] = profile;
        start.Environment["USERPROFILE"] = profile;
        start.Environment["CODEXLB_API_KEY"] = "";
        using var process = Process.Start(start)!;
        _ = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var notifications = new List<JsonNode>();
        try
        {
            await RequestAsync("initialize", 1, new { clientInfo = new { name = "limits_mention_test", version = "1.0.0" }, capabilities = new { experimentalApi = true } });
            await process.StandardInput.WriteLineAsync("{\"method\":\"initialized\"}");
            var thread = await RequestAsync("thread/start", 2, new { cwd = profile, modelProvider = "codex-lb", model = "gpt-5.6-terra", approvalPolicy = "never", sandbox = "read-only", ephemeral = true });
            var threadId = (string)thread["thread"]!["id"]!;
            await RequestAsync("turn/start", 3, new
            {
                threadId,
                input = new object[]
                {
                    new { type = "text", text = "[@codex-lb limits](plugin://codex-lb-limits@personal)", text_elements = Array.Empty<object>() },
                    new { type = "mention", name = "codex-lb limits", path = "plugin://codex-lb-limits@personal" }
                }
            });
            while (!notifications.Any(item => (string?)item["method"] == "turn/completed"))
                notifications.Add(await ReadAsync());
            Assert.Equal("completed", (string?)notifications.First(item => (string?)item["method"] == "turn/completed")["params"]!["turn"]!["status"]);
            return notifications;
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        async Task<JsonNode> RequestAsync(string method, int id, object parameters)
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { method, id, @params = parameters }));
            while (true)
            {
                var item = await ReadAsync();
                if (item["id"] is JsonValue value && value.TryGetValue<int>(out var responseId) && responseId == id)
                {
                    Assert.Null(item["error"]);
                    return item["result"]!;
                }
                notifications.Add(item);
            }
        }

        async Task<JsonNode> ReadAsync()
        {
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.False(string.IsNullOrEmpty(line), "App Server closed before returning the plugin mention result.");
            return JsonNode.Parse(line)!;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunCodexAsync(string cli, string home, string profile, IReadOnlyList<string> arguments, string? input = null)
    {
        var startInfo = new ProcessStartInfo(cli)
        {
            WorkingDirectory = profile,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.Environment["CODEX_HOME"] = home;
        startInfo.Environment["HOME"] = profile;
        startInfo.Environment["USERPROFILE"] = profile;
        startInfo.Environment["CODEXLB_API_KEY"] = ""; // Force the bundled hook to read the fixture's .env.
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)!;
        if (input is not null)
        {
            await process.StandardInput.WriteLineAsync(input);
        }
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var drain = new CancellationTokenSource();
        var stdout = ReadOutputAsync(process.StandardOutput, drain.Token);
        var stderr = ReadOutputAsync(process.StandardError, drain.Token);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        // Remote catalog Git children may retain inherited pipe handles after Codex exits.
        drain.CancelAfter(TimeSpan.FromSeconds(1));
        return (process.ExitCode, await stdout + await stderr);
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        try
        {
            while (await reader.ReadLineAsync(cancellationToken) is { } line) output.AppendLine(line);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        return output.ToString();
    }

    private sealed class UsageEndpoint : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cancellation = new();
        private readonly Task loop;
        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<string> Credentials { get; } = new();
        public int Status { get; set; } = 200;
        public Uri Endpoint { get; }

        public UsageEndpoint()
        {
            listener.Start();
            Endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/tenant/v1/");
            loop = ServeAsync();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (!cancellation.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(cancellation.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    Requests.Enqueue(await reader.ReadLineAsync(cancellation.Token) ?? "");
                    while (await reader.ReadLineAsync(cancellation.Token) is { Length: > 0 } header)
                        if (header.StartsWith("Authorization: ", StringComparison.OrdinalIgnoreCase)) Credentials.Enqueue(header[15..]);
                    var body = Encoding.UTF8.GetBytes("""{"request_count":4,"limits":[{"limit_type":"requests","limit_window":"day","source":"api_key_limit","max_value":10,"current_value":4,"remaining_value":6,"reset_at":"2026-09-30T07:37:47.1101880+00:00"}]}""");
                    var response = Encoding.ASCII.GetBytes($"HTTP/1.1 {Status} Test\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(response, cancellation.Token);
                    await stream.WriteAsync(body, cancellation.Token);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            cancellation.Cancel();
            await loop;
            listener.Stop();
            cancellation.Dispose();
        }
    }

    private sealed class CodexIntegrationFactAttribute : FactAttribute
    {
        public CodexIntegrationFactAttribute()
        {
            if (new[] { "CODEX_HOOK_TEST_CLI", "CODEX_HOOK_TEST_INSTALLER", "CODEX_HOOK_TEST_ROOT" }.Any(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))))
                Skip = "Set CODEX_HOOK_TEST_CLI, CODEX_HOOK_TEST_INSTALLER and CODEX_HOOK_TEST_ROOT to run the real Codex integration.";
        }
    }
}
