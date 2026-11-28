namespace OpencodeEtProxy.Codex;

public sealed class CodexPluginCommandException(string command, IReadOnlyList<string> attempts)
    : InvalidOperationException($"codex plugin {command} не завершился успешно.")
{
    public string Command { get; } = command;
    public IReadOnlyList<string> Attempts { get; } = attempts;
}
