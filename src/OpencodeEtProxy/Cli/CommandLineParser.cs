using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy.Cli;

public static class CommandLineParser
{
    public static string HelpText => "Служебные команды настройки ChatGPT Desktop и плагина Custom Provider Limits.\nКоманды: install, status, usage, doctor, repair, uninstall, help\nАдрес можно задать через --url, в connection.json рядом с EXE или в сохранённых настройках провайдера.\nОпции: --url <url> (также --base-url), --model <id>, --reasoning-effort none|minimal|low|medium|high|xhigh, --codex-home <path>, --no-activate.\nusage [--json | --summary] [--no-prompt]: GET /v1/usage с Bearer API key, без генерации и изменения настроек. --no-prompt запрещает запрос ключа. --summary показывает личный расход в процентах и локальное время сброса. JSON сохраняет единицы API.\nМодель и reasoning сохраняются без явного переопределения. API key читается из CODEXLB_API_KEY, затем из .env выбранного Codex home при совпадении адреса сервера. Не передавайте ключ в аргументах.";

    public static CommandOptions Parse(string[] args, string? defaultBaseUrl = null)
    {
        var index = 0;
        var command = InstallerCommand.Install;
        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            command = ParseCommand(args[0]);
            index++;
        }

        var url = defaultBaseUrl;
        string? model = null;
        string? reasoningEffort = null;
        string? codexHome = null;
        var noActivate = false;
        var json = false;
        var noPrompt = false;
        var summary = false;
        while (index < args.Length)
        {
            switch (args[index])
            {
                case "--url":
                case "--base-url":
                    url = ReadValue(args, ref index, "--url");
                    break;
                case "--client":
                    if (ReadValue(args, ref index, "--client") != "codex")
                    {
                        throw new ArgumentException("Поддерживается только --client codex.");
                    }

                    break;
                case "--model":
                    model = ReadValue(args, ref index, "--model");
                    if (model.Any(char.IsWhiteSpace) || model.Any(char.IsControl))
                    {
                        throw new ArgumentException("Некорректный model ID.");
                    }

                    break;
                case "--reasoning-effort":
                    reasoningEffort = ReadValue(args, ref index, "--reasoning-effort");
                    if (reasoningEffort is not ("none" or "minimal" or "low" or "medium" or "high" or "xhigh"))
                    {
                        throw new ArgumentException("Некорректный reasoning effort.");
                    }

                    break;
                case "--codex-home":
                    codexHome = ReadValue(args, ref index, "--codex-home");
                    break;
                case "--no-activate":
                    noActivate = true;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--summary":
                    summary = true;
                    break;
                case "--no-prompt":
                    noPrompt = true;
                    break;
                case "--help" or "-h":
                    command = InstallerCommand.Help;
                    break;
                default:
                    throw new ArgumentException("Неизвестный аргумент. См. help.");
            }

            index++;
        }

        if (json && command is not (InstallerCommand.Usage or InstallerCommand.Help))
        {
            throw new ArgumentException("--json доступен только для usage.");
        }

        if (noPrompt && command is not (InstallerCommand.Usage or InstallerCommand.Help))
        {
            throw new ArgumentException("--no-prompt доступен только для usage.");
        }

        if (summary && command is not (InstallerCommand.Usage or InstallerCommand.Help))
        {
            throw new ArgumentException("--summary доступен только для usage.");
        }

        if (summary && json && command != InstallerCommand.Help)
        {
            throw new ArgumentException("--summary и --json нельзя использовать вместе.");
        }

        return new CommandOptions(command, url is null ? null : NormalizeBaseUri(url), model, reasoningEffort, codexHome, noActivate) { Json = json, NoPrompt = noPrompt, Summary = summary };
    }

    public static Uri NormalizeBaseUri(string value)
    {
        return new CodexLbConnection(value).OpenAiBaseUri;
    }

    private static InstallerCommand ParseCommand(string value)
    {
        return value.ToLowerInvariant() switch
        {
            "install" => InstallerCommand.Install,
            "status" => InstallerCommand.Status,
            "usage" => InstallerCommand.Usage,
            "doctor" => InstallerCommand.Doctor,
            "repair" => InstallerCommand.Repair,
            "uninstall" => InstallerCommand.Uninstall,
            "help" => InstallerCommand.Help,
            _ => throw new ArgumentException("Неизвестная команда. См. help.")
        };
    }

    private static string ReadValue(string[] args, ref int index, string option)
    {
        index++;
        if (index >= args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Не указано значение {option}.");
        }

        return args[index];
    }
}
