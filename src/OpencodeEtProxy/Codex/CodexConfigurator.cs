using System.Text.Json;
using System.Text;
using OpencodeEtProxy.Storage;
using Tomlyn;
using Tomlyn.Model;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.Codex;

public sealed class CodexConfigurator
{
    private readonly AtomicFileWriter writer = new();
    private readonly SecureStorage security = new();
    private readonly BackupStore backups = new();
    private readonly CodexConfigEditor configEditor = new();
    private readonly CodexEnvEditor envEditor = new();
    private readonly Action<string>? beforeWrite;
    private readonly InvocationDiagnostics? diagnostics;
    private readonly ICodexProcessChecker processChecker;

    public CodexConfigurator(Action<string>? beforeWrite = null, InvocationDiagnostics? diagnostics = null, ICodexProcessChecker? processChecker = null)
    {
        this.beforeWrite = beforeWrite;
        this.diagnostics = diagnostics;
        this.processChecker = processChecker ?? new CodexProcessChecker();
    }

    public static string ResolveHome(string? overrideHome = null)
    {
        var home = overrideHome ?? Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        }

        return Path.GetFullPath(home);
    }

    public void Configure(string? home, Uri endpoint, string apiKey, string? model = null, string? reasoningEffort = null, bool activate = true, bool? configureModelCatalog = null, bool configureNativeUsage = false)
    {
        diagnostics?.SetStage(DiagnosticStage.CodexPreflight);
        processChecker.EnsureStopped();
        diagnostics?.RegisterSecret(apiKey);
        diagnostics?.SetStage(DiagnosticStage.CodexConfigure);
        try
        {
            var directory = ResolveHome(home);
            var paths = Paths(directory);
            diagnostics?.SetStage(DiagnosticStage.CodexConfigure, paths[0]);
            var snapshot = ReadSnapshot(paths);
            diagnostics?.SetStage(DiagnosticStage.CodexConfigure, paths[0]);
            var config = ReadText(paths[0]);
            diagnostics?.SetStage(DiagnosticStage.CodexConfigure, paths[1]);
            var env = ReadText(paths[1]);
            diagnostics?.SetStage(DiagnosticStage.CodexConfigure, paths[0]);
            var nextConfig = (config with { Text = configEditor.Apply(config.Text, endpoint, model, reasoningEffort, activate, configureModelCatalog, configureNativeUsage) }).GetBytes();
            diagnostics?.SetStage(DiagnosticStage.CodexConfigure, paths[1]);
            var nextEnv = (env with { Text = envEditor.Apply(env.Text, apiKey) }).GetBytes();
            diagnostics?.SetStage(DiagnosticStage.CodexConfigure, paths[2]);
            var state = LoadState(paths);
            if (Same(snapshot[paths[0]], nextConfig) && Same(snapshot[paths[1]], nextEnv))
            {
                return;
            }

            state = new CodexInstallState(state is null ? snapshot[paths[0]] : state.OriginalConfig, state is null ? snapshot[paths[1]] : state.OriginalEnv, nextConfig, nextEnv);
            Transact(paths, snapshot, () =>
            {
                security.EnsureProtectedDirectory(Path.GetDirectoryName(paths[2]) ?? throw new InvalidOperationException());
                if (snapshot[paths[2]] is null)
                {
                    backups.Capture(paths[0], paths[3]);
                    backups.Capture(paths[1], paths[4]);
                }

                WriteChanged(paths[0], nextConfig);
                WriteChanged(paths[1], nextEnv);
                WriteChanged(paths[2], JsonSerializer.SerializeToUtf8Bytes(state));
            });
        }
        catch (Exception error)
        {
            throw InvocationDiagnostics.WithCode(new InvalidOperationException("Codex configuration failed; inspect configuration and storage permissions. Recovery backups are retained if rollback fails.", error), DiagnosticCode.CodexConfiguration);
        }
    }

    public bool Status(string? home, Uri endpoint, string? model = null, string? reasoningEffort = null, bool activate = true)
    {
        diagnostics?.SetStage(DiagnosticStage.Status);
        try
        {
            Console.WriteLine(FindCli() ? "Codex CLI found on PATH; desktop installation uncertain." : "Codex CLI not found on PATH; desktop installation uncertain.");
            var paths = Paths(ResolveHome(home));
            diagnostics?.SetStage(DiagnosticStage.Status, paths[0]);
            if (!File.Exists(paths[0]))
            {
                Console.WriteLine("Codex config absent; provider missing.");
                diagnostics?.Report(InvocationDiagnostics.WithCode(new InvalidDataException(), DiagnosticCode.ConfigurationMismatch));
                return false;
            }

            var config = ReadText(paths[0]).Text;
            var document = Toml.Parse(config);
            if (document.HasErrors)
            {
                var position = document.Diagnostics.First().Span.Start;
                diagnostics?.Report(InvocationDiagnostics.WithCode(new FormatException(), DiagnosticCode.TomlSyntax, position.Line + 1, position.Column + 1));
                return false;
            }

            var table = Toml.ToModel(config);
            if (!table.TryGetValue("model_providers", out var providers) || providers is not TomlTable providerTable || !providerTable.ContainsKey("codex-lb"))
            {
                Console.WriteLine("Codex config present; provider missing.");
                diagnostics?.Report(InvocationDiagnostics.WithCode(new InvalidDataException(), DiagnosticCode.ConfigurationMismatch));
                return false;
            }

            try
            {
                configEditor.Validate(config, endpoint, model, reasoningEffort, activate);
            }
            catch (FormatException error)
            {
                Console.WriteLine("Codex config present; provider differs.");
                diagnostics?.Report(InvocationDiagnostics.WithCode(error, DiagnosticCode.ConfigurationMismatch));
                return false;
            }

            var hasKey = !string.IsNullOrEmpty(envEditor.GetApiKey(ReadText(paths[1]).Text));
            if (!hasKey)
            {
                diagnostics?.Report(InvocationDiagnostics.WithCode(new InvalidDataException(), DiagnosticCode.InvalidCredential));
            }
            Console.WriteLine(hasKey ? "Codex config present; provider matches; API key present." : "Codex config present; provider matches; API key missing.");
            return hasKey;
        }
        catch (Exception error)
        {
            diagnostics?.Report(error);
            Console.WriteLine("Codex config unavailable or provider differs.");
            return false;
        }
    }

    public void UseOpenAi(string? home)
    {
        processChecker.EnsureStopped();
        var paths = Paths(ResolveHome(home));
        var snapshot = ReadSnapshot(paths);
        var config = ReadText(paths[0]);
        var nextConfig = (config with { Text = configEditor.UseOpenAi(config.Text) }).GetBytes();
        var state = LoadState(paths);
        Transact(paths, snapshot, () =>
        {
            if (snapshot[paths[0]] is not null)
            {
                WriteChanged(paths[0], nextConfig);
            }

            if (state is not null)
            {
                WriteChanged(paths[2], JsonSerializer.SerializeToUtf8Bytes(state with { InstalledConfig = nextConfig }));
            }
        });
    }

    public void ActivateProvider(string? home)
    {
        UpdateConfig(home, configEditor.ActivateProvider);
    }

    public void EnableNativeUsage(string? home, CodexLb.CodexLbConnection connection)
    {
        UpdateConfig(home, text => configEditor.EnableNativeUsage(text, connection));
    }

    public void UpdateModelCatalog(string? home, bool replaceLocalCatalog)
    {
        UpdateConfig(home, text => configEditor.UpdateModelCatalog(text, replaceLocalCatalog));
    }

    public void UseBundledModelCatalog(string? home)
    {
        UpdateConfig(home, configEditor.UseBundledModelCatalog);
    }

    private void UpdateConfig(string? home, Func<string, string> update)
    {
        processChecker.EnsureStopped();
        var paths = Paths(ResolveHome(home));
        var snapshot = ReadSnapshot(paths);
        var config = ReadText(paths[0]);
        var nextConfig = (config with { Text = update(config.Text) }).GetBytes();
        var state = LoadState(paths);
        Transact(paths, snapshot, () =>
        {
            WriteChanged(paths[0], nextConfig);
            if (state is not null)
            {
                WriteChanged(paths[2], JsonSerializer.SerializeToUtf8Bytes(state with { InstalledConfig = nextConfig }));
            }
        });
    }

    public void SaveApiKey(string? home, string apiKey)
    {
        processChecker.EnsureStopped();
        var paths = Paths(ResolveHome(home));
        var snapshot = ReadSnapshot(paths);
        var env = ReadText(paths[1]);
        var nextEnv = (env with { Text = envEditor.Apply(env.Text, apiKey) }).GetBytes();
        var state = LoadState(paths);
        Transact(paths, snapshot, () =>
        {
            WriteChanged(paths[1], nextEnv);
            if (state is not null)
            {
                WriteChanged(paths[2], JsonSerializer.SerializeToUtf8Bytes(state with { InstalledEnv = nextEnv }));
            }
        });
    }

    public void ResetToOpenAi(string? home)
    {
        processChecker.EnsureStopped();
        var directory = ResolveHome(home);
        var recoveryDirectories = new[] { ".opencode-luna-proxy-codex", ".OpencodeEtProxy-codex" }.Select(name => Path.Combine(directory, name)).ToArray();
        var paths = new[] { Path.Combine(directory, "config.toml"), Path.Combine(directory, ".env") }.Concat(recoveryDirectories.SelectMany(path => new[] { "state.json", "config.original", "env.original" }.Select(name => Path.Combine(path, name)))).ToArray();
        foreach (var path in paths)
        {
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("A reset target is a link.");
            }
        }

        var snapshot = ReadSnapshot(paths);
        var config = ReadText(paths[0]);
        var env = ReadText(paths[1]);
        var nextConfig = (config with { Text = configEditor.ResetToOpenAi(config.Text) }).GetBytes();
        var nextEnv = (env with { Text = envEditor.RemoveApiKey(env.Text) }).GetBytes();
        Transact(paths, snapshot, () =>
        {
            if (snapshot[paths[0]] is not null)
            {
                WriteChanged(paths[0], nextConfig);
            }

            if (snapshot[paths[1]] is not null)
            {
                WriteChanged(paths[1], nextEnv);
            }

            foreach (var path in paths.Skip(2))
            {
                WriteChanged(path, null);
            }
        });
        foreach (var path in recoveryDirectories)
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
    }

    public bool Uninstall(string? home)
    {
        diagnostics?.SetStage(DiagnosticStage.CodexPreflight);
        processChecker.EnsureStopped();
        diagnostics?.SetStage(DiagnosticStage.Uninstall);
        try
        {
            var directory = ResolveHome(home);
            var paths = Paths(directory);
            diagnostics?.SetStage(DiagnosticStage.Uninstall, paths[0]);
            var state = LoadState(paths);
            if (state is null)
            {
                return true;
            }

            var snapshot = ReadSnapshot(paths);
            var configConflicts = new List<string>();
            var envConflicts = new List<string>();
            diagnostics?.SetStage(DiagnosticStage.Uninstall, paths[0]);
            var config = Merge(state.OriginalConfig, state.InstalledConfig, snapshot[paths[0]], configEditor.Restore, configConflicts);
            diagnostics?.SetStage(DiagnosticStage.Uninstall, paths[1]);
            var env = Merge(state.OriginalEnv, state.InstalledEnv, snapshot[paths[1]], envEditor.Restore, envConflicts);
            var complete = configConflicts.Count == 0 && envConflicts.Count == 0;

            Transact(paths, snapshot, () =>
            {
                WriteChanged(paths[0], config);
                WriteChanged(paths[1], env);
                foreach (var path in complete ? paths.Skip(2) : [])
                {
                    WriteChanged(path, null);
                }
            });
            ReportConflicts(paths[0], configConflicts);
            ReportConflicts(paths[1], envConflicts);
            return complete;
        }
        catch (Exception error)
        {
            diagnostics?.Report(error);
            Console.WriteLine("Codex uninstall failed; recovery backups retained if rollback fails.");
            return false;
        }
    }

    private void Transact(string[] paths, Dictionary<string, byte[]?> snapshot, Action operation)
    {
        var missingDirectories = new List<string>();
        for (var current = Path.GetDirectoryName(paths[2]); current is not null && !Directory.Exists(current); current = Path.GetDirectoryName(current))
        {
            missingDirectories.Add(current);
        }

        try
        {
            operation();
        }
        catch (Exception error)
        {
            diagnostics?.Report(error);
            var recoveryErrors = new List<Exception>();
            var restored = true;
            foreach (var path in paths.Take(2))
            {
                try
                {
                    Restore(path, snapshot[path]);
                }
                catch (Exception recoveryError)
                {
                    restored = false;
                    recoveryErrors.Add(recoveryError);
                    diagnostics?.SetStage(DiagnosticStage.Rollback, path);
                    diagnostics?.Report(recoveryError);
                }
            }

            try
            {
                foreach (var path in paths.Skip(2))
                {
                    if (restored || snapshot[path] is not null)
                    {
                        Restore(path, snapshot[path]);
                    }
                }

                if (restored)
                {
                    foreach (var path in missingDirectories)
                    {
                        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                        {
                            Directory.Delete(path);
                        }
                    }
                }
            }
            catch (Exception recoveryError)
            {
                recoveryErrors.Add(recoveryError);
                diagnostics?.SetStage(DiagnosticStage.Rollback);
                diagnostics?.Report(recoveryError);
            }

            if (recoveryErrors.Count > 0)
            {
                throw new AggregateException("Codex transaction and recovery failed.", new[] { error }.Concat(recoveryErrors));
            }

            throw;
        }
    }

    private static byte[]? Merge(byte[]? original, byte[] installed, byte[]? current, Func<string, string, string, ICollection<string>, string> restore, ICollection<string> conflicts)
    {
        if (Same(current, installed))
        {
            return original;
        }

        var encoding = new UTF8Encoding(false, true);
        var text = current is null ? string.Empty : encoding.GetString(current);
        var merged = restore(original is null ? string.Empty : encoding.GetString(original), encoding.GetString(installed), text, conflicts);
        return merged == text ? current : Encoding.UTF8.GetBytes(merged);
    }

    private void ReportConflicts(string path, List<string> fields)
    {
        if (fields.Count == 0)
        {
            return;
        }

        Console.WriteLine($"Codex uninstall partial conflict ({Path.GetFileName(path)}): {string.Join(", ", fields)}. User values preserved; recovery state retained for retry.");
        diagnostics?.SetStage(DiagnosticStage.Uninstall, path);
        diagnostics?.Report(InvocationDiagnostics.WithOwnedFields(new InvalidDataException(), fields));
    }

    private void WriteChanged(string path, byte[]? content)
    {
        diagnostics?.SetStage(diagnostics.Stage, path);
        if (!Same(ReadBytes(path), content))
        {
            beforeWrite?.Invoke(path);
            Restore(path, content);
        }
    }

    private void Restore(string path, byte[]? content)
    {
        if (Same(ReadBytes(path), content))
        {
            return;
        }

        if (content is null)
        {
            File.Delete(path);
        }
        else
        {
            writer.Write(path, content, true);
        }
    }

    private static CodexInstallState? LoadState(string[] paths)
    {
        if (!File.Exists(paths[2]))
        {
            if (File.Exists(paths[3]) || File.Exists(paths[4]))
            {
                throw new InvalidOperationException("Codex recovery state is incomplete.");
            }

            return null;
        }

        var state = JsonSerializer.Deserialize<CodexInstallState>(File.ReadAllBytes(paths[2]));
        if (state is null || state.InstalledConfig is null || state.InstalledEnv is null || !Same(state.OriginalConfig, ReadBytes(paths[3])) || !Same(state.OriginalEnv, ReadBytes(paths[4])))
        {
            throw new InvalidOperationException("Codex recovery state is invalid.");
        }

        return state;
    }

    private static string[] Paths(string home)
    {
        var legacy = Path.Combine(home, ".opencode-luna-proxy-codex");
        var state = Directory.Exists(legacy) ? legacy : Path.Combine(home, ".OpencodeEtProxy-codex");
        return [Path.Combine(home, "config.toml"), Path.Combine(home, ".env"), Path.Combine(state, "state.json"), Path.Combine(state, "config.original"), Path.Combine(state, "env.original")];
    }

    private Dictionary<string, byte[]?> ReadSnapshot(string[] paths)
    {
        return paths.ToDictionary(path => path, path =>
        {
            diagnostics?.SetStage(diagnostics.Stage, path);
            return ReadBytes(path);
        });
    }

    private static byte[]? ReadBytes(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static TextFileContent ReadText(string path) => File.Exists(path) ? TextFileContent.Read(path) : TextFileContent.Create(string.Empty);

    private static bool Same(byte[]? left, byte[]? right) => left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    private static bool FindCli()
    {
        var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat", "" } : new[] { "" };
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                var path = Path.Combine(directory.Trim('"'), "codex" + extension);
                if (File.Exists(path) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
