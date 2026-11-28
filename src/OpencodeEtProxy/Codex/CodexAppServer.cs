using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpencodeEtProxy.Codex;

public sealed class CodexAppServer : IDisposable
{
    private readonly Process process;

    private CodexAppServer(Process process)
    {
        this.process = process;
    }

    public static async Task<CodexAppServer> StartAsync(string executable, string profile, string codexHome, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = profile
        };
        if (OperatingSystem.IsWindows() && executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            startInfo.Arguments = "/d /s /c \"\"" + executable + "\" app-server --stdio\"";
        }
        else
        {
            startInfo.FileName = executable;
            startInfo.ArgumentList.Add("app-server");
            startInfo.ArgumentList.Add("--stdio");
        }

        startInfo.Environment["CODEX_HOME"] = codexHome;
        startInfo.Environment["HOME"] = profile;
        startInfo.Environment["USERPROFILE"] = profile;
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Не удалось запустить Codex App Server.");
        _ = process.StandardError.ReadToEndAsync();
        var appServer = new CodexAppServer(process);
        try
        {
            await appServer.RequestAsync("initialize", 1, new JsonObject
            {
                ["clientInfo"] = new JsonObject
                {
                    ["name"] = "codex_custom_provider",
                    ["title"] = "CodexCustomProvider",
                    ["version"] = "1.6.1"
                },
                ["capabilities"] = new JsonObject { ["experimentalApi"] = true }
            }, cancellationToken);
            await appServer.WriteAsync(new JsonObject { ["method"] = "initialized" }, cancellationToken);
            return appServer;
        }
        catch
        {
            appServer.Dispose();
            throw;
        }
    }

    public async Task<JsonNode> RequestAsync(string method, int id, JsonNode parameters, CancellationToken cancellationToken)
    {
        await WriteAsync(new JsonObject { ["method"] = method, ["id"] = id, ["params"] = parameters }, cancellationToken);
        for (var count = 0; count < 100; count++)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                throw new InvalidOperationException("Codex App Server завершился до ответа.");
            }

            JsonNode? message;
            try
            {
                message = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }

            if (message is not JsonObject || message["id"] is not JsonValue responseId || !responseId.TryGetValue<int>(out var value) || value != id)
            {
                continue;
            }

            if (message["error"] is not null)
            {
                throw new InvalidOperationException($"Codex App Server отклонил запрос {method}.");
            }

            return message["result"]?.DeepClone() ?? throw new InvalidOperationException($"Codex App Server не вернул результат {method}.");
        }

        throw new InvalidOperationException($"Codex App Server не ответил на запрос {method}.");
    }

    public void Dispose()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }

            process.StandardInput.Close();
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    private async Task WriteAsync(JsonNode message, CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), cancellationToken);
        await process.StandardInput.FlushAsync(cancellationToken);
    }
}
