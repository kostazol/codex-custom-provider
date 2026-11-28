using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Storage;
using Tomlyn;
using Tomlyn.Model;

namespace OpencodeEtProxy.CodexLb;

public static class CodexCredentialResolver
{
    public static string? ReadSavedKey(string? codexHome, Uri endpoint)
    {
        try
        {
            var home = CodexConfigurator.ResolveHome(codexHome);
            var envPath = Path.Combine(home, ".env");
            var savedEndpoint = ReadSavedEndpoint(home);
            if (File.Exists(envPath) && savedEndpoint is not null && savedEndpoint == new CodexLbConnection(endpoint.ToString()).BaseUri)
            {
                return new CodexEnvEditor().GetApiKey(TextFileContent.Read(envPath).Text);
            }
        }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    public static Uri? ReadSavedEndpoint(string? codexHome)
    {
        try
        {
            var configPath = Path.Combine(CodexConfigurator.ResolveHome(codexHome), "config.toml");
            if (File.Exists(configPath))
            {
                var text = TextFileContent.Read(configPath).Text;
                if (!Toml.Parse(text).HasErrors)
                {
                    var table = Toml.ToModel(text);
                    if (table.TryGetValue("model_providers", out var providers) && providers is TomlTable providerTable && providerTable.TryGetValue("codex-lb", out var provider) && provider is TomlTable settings && settings.TryGetValue("base_url", out var savedEndpoint) && savedEndpoint is string url)
                    {
                        return new CodexLbConnection(url).BaseUri;
                    }
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }
}
