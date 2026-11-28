using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OpencodeEtProxy.Codex;

namespace OpencodeEtProxy;

public static class LunaMcpServer
{
    public const string ResourceUri = "ui://custom-provider-limits/dashboard";
    public const string Title = CustomProviderLimits.DisplayName;
    public const string Version = "0.4.5";

    public static async Task<McpServer> CreateAsync(string pluginRoot, Func<CancellationToken, Task<JsonElement>> readUsage, ITransport transport, CancellationToken cancellationToken)
    {
        var template = await File.ReadAllTextAsync(Path.Combine(pluginRoot, "ui", "index.html"), cancellationToken);
        var script = await File.ReadAllTextAsync(Path.Combine(pluginRoot, "ui", "app.js"), cancellationToken);
        var icon = await File.ReadAllBytesAsync(Path.Combine(pluginRoot, "assets", "icon.svg"), cancellationToken);
        var html = template.Replace("<!-- CUSTOM_PROVIDER_LIMITS_APP_SCRIPT -->", Regex.Replace(script, "</script", "<\\/script", RegexOptions.IgnoreCase), StringComparison.Ordinal);
        var icons = new List<Icon> { new() { Source = "data:image/svg+xml;base64," + Convert.ToBase64String(icon), MimeType = "image/svg+xml", Sizes = ["64x64"] } };
        var schema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false });
        var annotations = new ToolAnnotations { ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = true };
        var tools = new List<Tool>
        {
            new()
            {
                Name = "custom_provider_limits",
                Title = Title,
                Description = "Открыть Custom Provider Limits, остаток личной квоты и время сброса.",
                Icons = icons,
                InputSchema = schema,
                Annotations = annotations,
                Meta = JsonNode.Parse("""{"ui":{"resourceUri":"ui://custom-provider-limits/dashboard"},"openai/ui":{"entrypoints":[{"type":"global"},{"type":"thread"}]}}""")!.AsObject()
            },
            new()
            {
                Name = "custom_provider_usage",
                Title = "Обновить Custom Provider Limits",
                Description = "Прочитать текущий снимок личных лимитов пользовательского провайдера.",
                InputSchema = schema,
                Annotations = annotations,
                Meta = JsonNode.Parse("""{"ui":{"visibility":["app"]}}""")!.AsObject()
            }
        };
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = CustomProviderLimits.PluginName, Title = Title, Version = Version, Icons = icons },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability(), Resources = new ResourcesCapability() },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = tools }),
                ListResourcesHandler = (_, _) => ValueTask.FromResult(new ListResourcesResult { Resources = [new Resource { Uri = ResourceUri, Name = Title, MimeType = "text/html;profile=mcp-app" }] }),
                ListResourceTemplatesHandler = (_, _) => ValueTask.FromResult(new ListResourceTemplatesResult { ResourceTemplates = [] }),
                ReadResourceHandler = (request, _) =>
                {
                    var requestedUri = request.Params?.Uri;
                    if (requestedUri is not (ResourceUri or "ui://luna-limits/dashboard"))
                    {
                        throw new McpProtocolException("Unknown resource.", McpErrorCode.InvalidParams);
                    }

                    return ValueTask.FromResult(new ReadResourceResult
                    {
                        Contents = [new TextResourceContents
                        {
                            Uri = requestedUri,
                            MimeType = "text/html;profile=mcp-app",
                            Text = html,
                            Meta = JsonNode.Parse("""{"ui":{"csp":{"connectDomains":[],"resourceDomains":[]}},"openai/ui":{"availableDisplayModes":["inline","fullscreen"]}}""")!.AsObject()
                        }]
                    });
                },
                CallToolHandler = async (request, token) =>
                {
                    if (request.Params?.Name is not ("custom_provider_limits" or "custom_provider_usage" or "luna_limits" or "luna_usage"))
                    {
                        throw new McpProtocolException("Unknown tool.", McpErrorCode.InvalidParams);
                    }

                    var parameters = JsonSerializer.SerializeToElement(request.JsonRpcRequest.Params);
                    if (request.Params.Arguments is { Count: > 0 } || (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("arguments", out var arguments) && arguments.ValueKind != JsonValueKind.Object))
                    {
                        throw new McpProtocolException("This tool accepts empty arguments.", McpErrorCode.InvalidParams);
                    }

                    var snapshot = await readUsage(token);
                    return new CallToolResult
                    {
                        Content = [new TextContentBlock { Text = snapshot.GetRawText() }],
                        StructuredContent = snapshot,
                        IsError = request.Params.Name is "custom_provider_usage" or "luna_usage" && snapshot.GetProperty("status").GetString() != "ok"
                    };
                }
            }
        };
        return McpServer.Create(transport, options);
    }
}
