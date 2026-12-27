using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Syntax;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.Codex;

public sealed class CodexConfigEditor
{
    public string ResetToOpenAi(string text)
    {
        return SelectOpenAi(text, true);
    }

    public string UseOpenAi(string text)
    {
        return SelectOpenAi(text, false);
    }

    public string EnableNativeUsage(string text, CodexLbConnection connection)
    {
        var bom = text.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var source = text[bom.Length..];
        var document = Parse(source);
        var config = Toml.ToModel(source);
        string[] provider = ["model_providers", "codex-lb"];
        if (Lookup(config, [.. provider, "base_url"]) is not string url ||
            new CodexLbConnection(url).BaseUri != connection.BaseUri ||
            Lookup(config, [.. provider, "env_key"]) is not "CODEXLB_API_KEY" ||
            Lookup(config, [.. provider, "requires_openai_auth"]) is not false ||
            Lookup(config, [.. provider, "usage_url"]) is { } usage && !Equals(usage, connection.MonthlyUsageUri.AbsoluteUri))
        {
            throw new FormatException("The saved provider changed or already specifies a usage endpoint.");
        }

        return bom + EditSettings(source, document, [([.. provider, "usage_url"], connection.NativeUsageUri.AbsoluteUri)], false);
    }

    public string ActivateProvider(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bom = text.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var source = text[bom.Length..];
        var document = Parse(source);
        var model = Toml.ToModel(source);
        if (Lookup(model, ["model_providers", "codex-lb"]) is not TomlTable)
        {
            throw new FormatException("The custom provider definition is missing.");
        }

        if (Lookup(model, ["model_provider"]) is "codex-lb")
        {
            return text;
        }

        var selected = document.KeyValues.FirstOrDefault(item => Path(item.Key).SequenceEqual(["model_provider"]));
        if (selected?.Value is { } value)
        {
            source = source.Remove(value.Span.Start.Offset, value.Span.End.Offset - value.Span.Start.Offset + 1).Insert(value.Span.Start.Offset, "\"codex-lb\"");
        }
        else
        {
            var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            source = "model_provider = \"codex-lb\"" + newline + source;
        }

        Parse(source);
        return bom + source;
    }

    private string SelectOpenAi(string text, bool removeProvider)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bom = text.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var source = text[bom.Length..];
        var document = Parse(source);
        var model = Toml.ToModel(source);
        var removals = new List<(int Start, int End)>();
        foreach (var item in document.KeyValues)
        {
            RemoveOwnedEntry([], item);
        }

        foreach (var table in document.Tables)
        {
            var path = Path(table.Name);
            if (Owned(path))
            {
                RemoveLine(table.Span.Start.Offset, table.Name!.Span.End.Offset);
            }

            foreach (var item in table.Items)
            {
                RemoveOwnedEntry(path, item);
            }
        }

        foreach (var removal in removals.Distinct().OrderByDescending(item => item.Start))
        {
            source = source.Remove(removal.Start, removal.End - removal.Start);
        }

        Parse(source);
        return bom + source;

        bool Owned(string[] path)
        {
            return path.Length > 0 && path[0] is "model_provider" or "model" or "model_reasoning_effort" or "model_verbosity" || removeProvider && Prefix(["model_providers", "codex-lb"], path);
        }

        void RemoveOwnedEntry(string[] context, KeyValueSyntax item)
        {
            var path = context.Concat(Path(item.Key)).ToArray();
            if (Owned(path))
            {
                RemoveLine(item.Key!.Span.Start.Offset, item.Value!.Span.End.Offset);
            }
            else if (removeProvider && Prefix(path, ["model_providers", "codex-lb"]) && Lookup(model, ["model_providers", "codex-lb"]) is not null)
            {
                throw new FormatException("Inline provider containers are unsupported for reset.");
            }
        }

        void RemoveLine(int start, int end)
        {
            var lineEnd = source.IndexOf('\n', end);
            removals.Add((LineStart(source, start), lineEnd < 0 ? source.Length : lineEnd + 1));
        }
    }

    public string Restore(string original, string installed, string current, ICollection<string> conflicts)
    {
        var before = Toml.ToModel(original.TrimStart('\uFEFF'));
        var after = Toml.ToModel(installed.TrimStart('\uFEFF'));
        var now = Toml.ToModel(current.TrimStart('\uFEFF'));
        var bom = current.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var source = current[bom.Length..];
        var document = Parse(source);
        var entries = document.KeyValues.Select(item => (Path: Path(item.Key), Item: item)).ToList();
        foreach (var table in document.Tables)
        {
            entries.AddRange(table.Items.Select(item => (Path: Path(table.Name).Concat(Path(item.Key)).ToArray(), Item: item)));
        }

        string[][] owned = [["model"], ["model_provider"], ["model_reasoning_effort"], .. new[] { "name", "base_url", "model_catalog_url", "usage_url", "wire_api", "env_key", "supports_websockets", "requires_openai_auth" }.Select(key => new[] { "model_providers", "codex-lb", key })];
        var edits = new List<(int Offset, int Length, string Text)>();
        foreach (var path in owned)
        {
            var previous = Lookup(before, path);
            var applied = Lookup(after, path);
            var present = Lookup(now, path);
            if (Equals(previous, applied) || Equals(present, previous))
            {
                continue;
            }

            var matches = entries.Where(entry => entry.Path.SequenceEqual(path)).ToArray();
            if (!Equals(present, applied) || matches.Length != 1 || matches[0].Item.Value is not { } value)
            {
                conflicts.Add(string.Join(".", path));
                continue;
            }

            if (previous is not null)
            {
                edits.Add((value.Span.Start.Offset, value.Span.End.Offset - value.Span.Start.Offset + 1, Literal(previous)));
            }
            else
            {
                var key = matches[0].Item.Key ?? throw new FormatException("Missing TOML key.");
                var start = key.Span.Start.Offset;
                var end = value.Span.End.Offset + 1;
                var lineEnd = source.IndexOf('\n', end);
                lineEnd = lineEnd < 0 ? source.Length : lineEnd + 1;
                if (string.IsNullOrWhiteSpace(source[end..lineEnd]))
                {
                    start = LineStart(source, start);
                    end = lineEnd;
                }

                edits.Add((start, end - start, string.Empty));
            }
        }

        foreach (var edit in edits.OrderByDescending(edit => edit.Offset))
        {
            source = source.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Text);
        }

        var merged = Parse(source);
        string[] provider = ["model_providers", "codex-lb"];
        if (Lookup(before, provider) is null)
        {
            var empty = merged.Tables.FirstOrDefault(table => table is not TableArraySyntax && Path(table.Name).SequenceEqual(provider) && !table.Items.Any());
            if (empty is not null)
            {
                var start = empty.Span.Start.Offset;
                var name = empty.Name ?? throw new FormatException("Missing TOML table name.");
                var end = source.IndexOf(']', name.Span.End.Offset) + 1;
                var lineEnd = source.IndexOf('\n', end);
                lineEnd = lineEnd < 0 ? source.Length : lineEnd + 1;
                if (string.IsNullOrWhiteSpace(source[end..lineEnd]))
                {
                    start = LineStart(source, start);
                    end = lineEnd;
                }

                source = source.Remove(start, end - start);
            }
        }

        if (!current.EndsWith('\n') && source.EndsWith('\n'))
        {
            source = source.EndsWith("\r\n", StringComparison.Ordinal) ? source[..^2] : source[..^1];
        }

        Parse(source);
        return bom + source;
    }

    private static object? Lookup(TomlTable table, string[] path)
    {
        object? value = table;
        foreach (var key in path)
        {
            if (value is not TomlTable current || !current.TryGetValue(key, out value))
            {
                return null;
            }
        }

        return value;
    }

    public string UpdateModelCatalog(string text, bool replaceLocalCatalog)
    {
        var bom = text.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var source = text[bom.Length..];
        var document = Parse(source);
        var config = Toml.ToModel(source);
        if (Lookup(config, ["model_providers", "codex-lb", "base_url"]) is not string baseUrl)
        {
            throw new FormatException("The saved custom provider endpoint is missing.");
        }

        if (Lookup(config, ["model_catalog_json"]) is string { Length: > 0 })
        {
            if (!replaceLocalCatalog)
            {
                throw new InvalidOperationException("The configuration currently selects a local model catalog.");
            }

            var setting = document.KeyValues.Single(item => Path(item.Key).SequenceEqual(["model_catalog_json"]));
            source = CommentSetting(source, setting);
            document = Parse(source);
        }

        var catalogUrl = new CodexLbConnection(baseUrl).CodexModelsUri.AbsoluteUri;
        var updated = EditSettings(source, document, [(["model_providers", "codex-lb", "model_catalog_url"], catalogUrl)], false);
        return bom + EnableApiKeyModelDiscovery(updated);
    }

    public string UseBundledModelCatalog(string text)
    {
        var bom = text.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var source = text[bom.Length..];
        var document = Parse(source);
        var config = Toml.ToModel(source);
        string[] provider = ["model_providers", "codex-lb"];
        if (Lookup(config, [.. provider, "base_url"]) is not string baseUrl ||
            !Equals(Lookup(config, [.. provider, "model_catalog_url"]), new CodexLbConnection(baseUrl).CodexModelsUri.AbsoluteUri))
        {
            return text;
        }

        return bom + CommentProviderCatalog(source, document);
    }

    private static string CommentProviderCatalog(string source, DocumentSyntax document)
    {
        string[] catalogPath = ["model_providers", "codex-lb", "model_catalog_url"];
        var entries = document.KeyValues.Select(item => (Path: Path(item.Key), Item: item))
            .Concat(document.Tables.SelectMany(table => table.Items.Select(item => (Path: Path(table.Name).Concat(Path(item.Key)).ToArray(), Item: item))));
        var setting = entries.SingleOrDefault(entry => entry.Path.SequenceEqual(catalogPath)).Item
            ?? throw new FormatException("Unsupported TOML model catalog setting.");
        return CommentSetting(source, setting);
    }

    private static string CommentSetting(string source, KeyValueSyntax setting)
    {
        var start = LineStart(source, setting.Key!.Span.Start.Offset);
        var end = source.IndexOf('\n', setting.Value!.Span.End.Offset + 1);
        end = end < 0 ? source.Length : end;
        var commented = "# " + source[start..end].Replace("\n", "\n# ", StringComparison.Ordinal);
        return source[..start] + commented + source[end..];
    }

    private static string EnableApiKeyModelDiscovery(string source)
    {
        const string feature = "api_key_model_discovery";
        var document = Parse(source);
        if (document.KeyValues.FirstOrDefault(item => Path(item.Key).SequenceEqual(["features"]))?.Value is InlineTableSyntax inline)
        {
            var setting = inline.Items.Select(item => item.KeyValue).SingleOrDefault(item => item is not null && Path(item.Key).SequenceEqual([feature]));
            if (setting?.Value is { } value)
            {
                return source.Remove(value.Span.Start.Offset, value.Span.End.Offset - value.Span.Start.Offset + 1)
                    .Insert(value.Span.Start.Offset, "true");
            }

            var separator = !inline.Items.Any() ? "" : inline.Items.Last().Comma is null ? ", " : " ";
            return source.Insert(inline.CloseBrace!.Span.Start.Offset, separator + feature + " = true");
        }

        return EditSettings(source, document, [(["features", feature], true)], false);
    }

    public string Apply(string text, Uri endpoint, string? model = null, string? reasoningEffort = null, bool activate = true, bool? configureModelCatalog = null, bool configureNativeUsage = false)
    {
        return Process(text, endpoint, model, reasoningEffort, activate, false, configureModelCatalog, configureNativeUsage);
    }

    public void Validate(string text, Uri endpoint, string? model = null, string? reasoningEffort = null, bool activate = true)
    {
        Process(text, endpoint, model, reasoningEffort, activate, true);
    }

    private static string Process(string text, Uri endpoint, string? model, string? reasoningEffort, bool activate, bool validate, bool? configureModelCatalog = null, bool configureNativeUsage = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(endpoint);
        if (model is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(model);
        }
        if (!endpoint.IsAbsoluteUri || (endpoint.Scheme != "http" && endpoint.Scheme != "https"))
        {
            throw new ArgumentException("An absolute HTTP endpoint is required.", nameof(endpoint));
        }

        var bom = text.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var source = text[bom.Length..];
        var document = Parse(source);
        var desired = new List<(string[] Path, object Value)>();
        if (activate)
        {
            desired.Add((["model_provider"], "codex-lb"));
            if (model is not null)
            {
                desired.Add((["model"], model));
            }
            if (reasoningEffort is not null)
            {
                desired.Add((["model_reasoning_effort"], reasoningEffort));
            }
        }

        string[] provider = ["model_providers", "codex-lb"];
        var baseUrl = endpoint.AbsoluteUri.TrimEnd('/');
        string[] catalogPath = [.. provider, "model_catalog_url"];
        desired.Add(([.. provider, "name"], "openai"));
        desired.Add(([.. provider, "base_url"], baseUrl));
        var previous = Toml.ToModel(source);
        var previousCatalog = Lookup(previous, catalogPath);
        var previousUrl = Lookup(previous, [.. provider, "base_url"]) as string;
        var addressChanged = !Equals(previousUrl, baseUrl);
        string[] usagePath = [.. provider, "usage_url"];
        var previousUsage = Lookup(previous, usagePath);
        if (previousUsage is not null && (previousUrl is null ||
            (!Equals(previousUsage, new CodexLbConnection(previousUrl).NativeUsageUri.AbsoluteUri) &&
             !Equals(previousUsage, new CodexLbConnection(previousUrl).MonthlyUsageUri.AbsoluteUri))))
        {
            throw new FormatException("Conflicting custom usage_url. Verify the gateway before sending credentials.");
        }
        if (configureNativeUsage || (addressChanged && previousUsage is not null))
        {
            desired.Add((usagePath, new CodexLbConnection(baseUrl).NativeUsageUri.AbsoluteUri));
        }
        if (configureModelCatalog == false && addressChanged && previousCatalog is string { Length: > 0 })
        {
            source = CommentProviderCatalog(source, document);
            document = Parse(source);
        }

        var shouldConfigureCatalog = configureModelCatalog != false &&
            (string.IsNullOrWhiteSpace(previousCatalog as string)
                ? configureModelCatalog == true || endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback
                : addressChanged);
        if (shouldConfigureCatalog)
        {
            desired.Add((catalogPath, CodexLbConnection.GetCodexModelsUri(endpoint).AbsoluteUri));
        }
        desired.Add(([.. provider, "wire_api"], "responses"));
        desired.Add(([.. provider, "env_key"], "CODEXLB_API_KEY"));
        desired.Add(([.. provider, "supports_websockets"], true));
        desired.Add(([.. provider, "requires_openai_auth"], false));
        var updated = EditSettings(source, document, desired, validate);
        return bom + (configureModelCatalog == true ? EnableApiKeyModelDiscovery(updated) : updated);
    }

    private static string EditSettings(string source, DocumentSyntax document, IReadOnlyList<(string[] Path, object Value)> desired, bool validate)
    {
        string[] provider = ["model_providers", "codex-lb"];
        var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var entries = new List<(string[] Path, KeyValueSyntax Item)>();
        var tables = document.Tables.ToArray();
        var contexts = new List<(string[] Path, int Offset)> { ([], tables.Length == 0 ? source.Length : LineStart(source, tables[0].Span.Start.Offset)) };
        foreach (var item in document.KeyValues)
        {
            entries.Add((Path(item.Key), item));
        }

        for (var index = 0; index < tables.Length; index++)
        {
            var table = tables[index];
            var path = Path(table.Name);
            if (table is TableArraySyntax)
            {
                if (desired.Any(value => Prefix(path, value.Path) || Prefix(value.Path, path)))
                {
                    throw new FormatException("Owned TOML array tables are unsupported.");
                }

                continue;
            }

            if (desired.Any(value => Prefix(value.Path, path)))
            {
                throw new FormatException("Owned TOML values cannot be tables.");
            }

            contexts.Add((path, index + 1 < tables.Length ? LineStart(source, tables[index + 1].Span.Start.Offset) : source.Length));
            foreach (var item in table.Items)
            {
                entries.Add(([.. path, .. Path(item.Key)], item));
            }
        }

        foreach (var entry in entries)
        {
            if (desired.Any(value => (Prefix(entry.Path, value.Path) || Prefix(value.Path, entry.Path)) && !entry.Path.SequenceEqual(value.Path)))
            {
                throw new FormatException("Owned TOML dotted or inline containers are unsupported.");
            }
        }

        var edits = new List<(int Offset, int Length, string Text)>();
        var insertions = new Dictionary<int, string>();
        var providerContext = contexts.Where(context => Prefix(context.Path, provider)).OrderByDescending(context => context.Path.Length).First();
        var appendProvider = providerContext.Path.Length < provider.Length && !entries.Any(entry => Prefix(provider, entry.Path));
        var appended = string.Empty;
        foreach (var value in desired)
        {
            var matches = entries.Where(entry => entry.Path.SequenceEqual(value.Path)).ToArray();
            var literal = Literal(value.Value);
            if (matches.Length > 1)
            {
                throw new FormatException("Duplicate owned TOML keys.");
            }

            if (matches.Length == 1)
            {
                var node = matches[0].Item.Value ?? throw new FormatException("Missing TOML value.");
                if (node is not StringValueSyntax && node is not BooleanValueSyntax)
                {
                    throw new FormatException("Unsupported owned TOML value.");
                }

                var start = node.Span.Start.Offset;
                var length = node.Span.End.Offset - start + 1;
                var current = Toml.ToModel("value = " + source.Substring(start, length))["value"];
                if (!Equals(current, value.Value))
                {
                    if (validate)
                    {
                        throw new FormatException("Codex configuration does not match the requested settings.");
                    }

                    edits.Add((start, length, literal));
                }
            }
            else
            {
                if (validate)
                {
                    throw new FormatException("Missing Codex configuration setting.");
                }

                var isProvider = Prefix(provider, value.Path);
                if (isProvider && appendProvider)
                {
                    appended += value.Path[^1] + " = " + literal + newline;
                }
                else
                {
                    var context = isProvider ? providerContext : contexts
                        .Where(candidate => Prefix(candidate.Path, value.Path))
                        .MaxBy(candidate => candidate.Path.Length);
                    var key = string.Join(".", value.Path.Skip(context.Path.Length));
                    insertions[context.Offset] = insertions.GetValueOrDefault(context.Offset, string.Empty) + key + " = " + literal + newline;
                }
            }
        }

        if (appended.Length > 0)
        {
            insertions[source.Length] = insertions.GetValueOrDefault(source.Length, string.Empty) + "[model_providers.codex-lb]" + newline + appended;
        }

        foreach (var insertion in insertions)
        {
            var prefix = insertion.Key > 0 && source[insertion.Key - 1] != '\n' ? newline : string.Empty;
            var added = prefix + insertion.Value;
            if (insertion.Key == source.Length && source.Length > 0 && !source.EndsWith('\n'))
            {
                added = added[..^newline.Length];
            }

            edits.Add((insertion.Key, 0, added));
        }

        foreach (var edit in edits.OrderByDescending(edit => edit.Offset))
        {
            source = source.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Text);
        }

        Parse(source);
        return source;
    }

    private static DocumentSyntax Parse(string text)
    {
        var document = Toml.Parse(text);
        if (document.HasErrors)
        {
            var position = document.Diagnostics.First().Span.Start;
            throw InvocationDiagnostics.WithCode(new FormatException("Invalid or unsupported TOML configuration."), DiagnosticCode.TomlSyntax, position.Line + 1, position.Column + 1);
        }

        return document;
    }

    private static string[] Path(KeySyntax? key)
    {
        if (key is null)
        {
            throw new FormatException("Missing TOML key.");
        }

        return new[] { Name(key.Key) }.Concat(key.DotKeys.Select(item => Name(item.Key))).ToArray();
    }

    private static string Name(BareKeyOrStringValueSyntax? key)
    {
        return key switch
        {
            BareKeySyntax bare => bare.Key?.Text ?? throw new FormatException("Missing TOML key text."),
            StringValueSyntax quoted => quoted.Value ?? throw new FormatException("Missing TOML key text."),
            _ => throw new FormatException("Unsupported TOML key.")
        };
    }

    private static bool Prefix(string[] prefix, string[] path)
    {
        return prefix.Length <= path.Length && prefix.SequenceEqual(path.Take(prefix.Length));
    }

    private static int LineStart(string text, int offset)
    {
        return offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
    }

    private static string Literal(object value)
    {
        var serialized = Toml.FromModel(new TomlTable { ["value"] = value });
        var node = Parse(serialized).KeyValues.First().Value ?? throw new FormatException("Missing serialized TOML value.");
        return serialized.Substring(node.Span.Start.Offset, node.Span.End.Offset - node.Span.Start.Offset + 1);
    }
}
