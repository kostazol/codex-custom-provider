namespace OpencodeEtProxy.Codex;

public sealed class CodexProcessException(bool running) : InvalidOperationException(running ? "Закройте Codex и повторите запуск." : "Не удалось проверить процессы Codex. Проверьте доступ к списку процессов и повторите запуск.")
{
    public bool Running { get; } = running;
}
