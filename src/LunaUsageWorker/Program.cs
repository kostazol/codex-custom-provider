using OpencodeEtProxy.Application;
using OpencodeEtProxy.Diagnostics;
using OpencodeEtProxy.CodexLb;
using ModelContextProtocol.Server;

namespace OpencodeEtProxy;

internal static class Program
{
    private static async Task Main(string[] args)
    {
        if (args is ["mcp-server"])
        {
            try
            {
                using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                var pluginRoot = Environment.GetEnvironmentVariable("CUSTOM_PROVIDER_LIMITS_PACKAGE_ROOT") ?? Directory.GetCurrentDirectory();
                var usageReader = new LunaUsageReader(new CodexLbClient(httpClient), pluginRoot, Environment.GetEnvironmentVariable);
                await using var server = await LunaMcpServer.CreateAsync(pluginRoot, usageReader.ReadAsync, new StdioServerTransport("custom-provider-limits"), CancellationToken.None);
                await server.RunAsync(CancellationToken.None);
            }
            catch
            {
                Console.Error.WriteLine("Не удалось запустить плагин «Custom Provider Limits».");
                Environment.ExitCode = ExitCodes.UnexpectedFailure;
            }

            return;
        }

        var diagnostics = new InvocationDiagnostics();
        Environment.ExitCode = await ConsoleSession.CreateDefault(diagnostics).RunAsync(args, (options, cancellationToken) => InstallerApplication.CreateDefault(diagnostics).RunAsync(options, cancellationToken), CancellationToken.None);
    }
}
