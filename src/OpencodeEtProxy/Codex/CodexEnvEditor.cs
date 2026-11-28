using System.Text;
using System.Text.RegularExpressions;

namespace OpencodeEtProxy.Codex;

public sealed class CodexEnvEditor
{
    private const string Variable = "CODEXLB_API_KEY";
    private readonly StringComparer variableComparer;

    public CodexEnvEditor() : this(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
    {
    }

    public CodexEnvEditor(StringComparer variableComparer)
    {
        ArgumentNullException.ThrowIfNull(variableComparer);
        this.variableComparer = variableComparer;
    }

    public string Apply(string text, string apiKey)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(apiKey);
        if (apiKey.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            throw new ArgumentException("API keys cannot contain newlines or NUL.", nameof(apiKey));
        }

        var finalNewline = text.EndsWith('\n');
        var entries = Scan(text, false);
        var literal = "\"" + apiKey.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$") + "\"";
        if (entries.Count == 0)
        {
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var hasContent = text.Length > 0 && text != "\uFEFF";
            var separator = hasContent && !text.EndsWith('\n') ? newline : string.Empty;
            var ending = !hasContent || text.EndsWith('\n') ? newline : string.Empty;
            return text + separator + Variable + "=" + literal + ending;
        }

        for (var index = entries.Count - 1; index >= 0; index--)
        {
            var entry = entries[index];
            if (index == 0)
            {
                var separator = entry.CommentStart == entry.ValueStart + entry.ValueLength ? " " : string.Empty;
                text = text.Remove(entry.ValueStart, entry.ValueLength).Insert(entry.ValueStart, literal + separator);
            }
            else if (entry.CommentStart >= 0)
            {
                text = text.Remove(entry.Start, entry.CommentStart - entry.Start);
            }
            else
            {
                text = text.Remove(entry.Start, entry.End - entry.Start);
            }
        }

        if (!finalNewline && text.EndsWith('\n'))
        {
            text = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text[..^1];
        }

        return text;
    }

    public string? GetApiKey(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var entries = Scan(text, true);
        return entries.Count == 0 ? null : entries[^1].Value;
    }

    public string RemoveApiKey(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var finalNewline = text.EndsWith('\n');
        foreach (var entry in Scan(text, false).AsEnumerable().Reverse())
        {
            text = text.Remove(entry.Start, (entry.CommentStart >= 0 ? entry.CommentStart : entry.End) - entry.Start);
        }

        if (!finalNewline && text.EndsWith('\n'))
        {
            text = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text[..^1];
        }

        return text;
    }

    public string Restore(string original, string installed, string current, ICollection<string> conflicts)
    {
        var previous = GetApiKey(original);
        var applied = GetApiKey(installed);
        var present = GetApiKey(current);
        if (previous == applied || present == previous)
        {
            return current;
        }

        if (present != applied)
        {
            conflicts.Add(Variable);
            return current;
        }

        if (previous is not null)
        {
            return Apply(current, previous);
        }

        var finalNewline = current.EndsWith('\n');
        foreach (var entry in Scan(current, true).AsEnumerable().Reverse())
        {
            current = current.Remove(entry.Start, (entry.CommentStart >= 0 ? entry.CommentStart : entry.End) - entry.Start);
        }

        if (!finalNewline && current.EndsWith('\n'))
        {
            current = current.EndsWith("\r\n", StringComparison.Ordinal) ? current[..^2] : current[..^1];
        }

        return current;
    }

    private List<(int Start, int End, int ValueStart, int ValueLength, int CommentStart, string Value)> Scan(string text, bool rejectInterpolation)
    {
        var entries = new List<(int Start, int End, int ValueStart, int ValueLength, int CommentStart, string Value)>();
        var offset = text.StartsWith('\uFEFF') ? 1 : 0;
        while (offset < text.Length)
        {
            var lineEnd = text.IndexOf('\n', offset);
            lineEnd = lineEnd < 0 ? text.Length : lineEnd;
            var line = text[offset..lineEnd];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                offset = lineEnd < text.Length ? lineEnd + 1 : text.Length;
                continue;
            }

            var match = Regex.Match(line, "^[^\\S\\r\\n]*(?:export[^\\S\\r\\n]+)?(?<name>[A-Za-z_][A-Za-z0-9_.]*)[^\\S\\r\\n]*=[^\\S\\r\\n]*");
            if (!match.Success)
            {
                throw new FormatException("Malformed dotenv assignment.");
            }

            var owned = variableComparer.Equals(match.Groups["name"].Value, Variable);
            var start = offset + match.Length;
            var end = start;
            var decoded = new StringBuilder();
            var quote = '\0';
            while (end < text.Length)
            {
                var character = text[end];
                if (quote == '\0' && (character == '\r' || character == '\n' || character == ' ' || character == '\t' || (end == start && character == '#')))
                {
                    break;
                }

                end++;
                if (quote == '\'')
                {
                    if (character == quote)
                    {
                        quote = '\0';
                    }
                    else
                    {
                        decoded.Append(character);
                    }
                }
                else if (character == '\\')
                {
                    if (end == text.Length)
                    {
                        throw new FormatException("Unsupported dotenv escape.");
                    }

                    var escaped = text[end++];
                    decoded.Append(escaped switch { '\\' or '\'' or '"' or '$' or ' ' => escaped, 'n' => '\n', _ => throw new FormatException("Unsupported dotenv escape.") });
                }
                else if (character == '$')
                {
                    if (owned && rejectInterpolation)
                    {
                        throw new FormatException("Unsupported dotenv interpolation.");
                    }

                    decoded.Append(character);
                }
                else if (quote != '\0' && character == quote)
                {
                    quote = '\0';
                }
                else if (quote == '\0' && (character == '\'' || character == '"'))
                {
                    quote = character;
                }
                else
                {
                    decoded.Append(character);
                }
            }

            if (quote != '\0')
            {
                throw new FormatException("Unterminated dotenv quoted value.");
            }

            lineEnd = text.IndexOf('\n', end);
            lineEnd = lineEnd < 0 ? text.Length : lineEnd;
            var trailing = end;
            while (trailing < lineEnd && char.IsWhiteSpace(text[trailing]))
            {
                trailing++;
            }

            var comment = trailing < lineEnd && text[trailing] == '#' ? trailing : -1;
            if (trailing < lineEnd && comment < 0)
            {
                throw new FormatException("Unsupported dotenv value.");
            }

            if (owned)
            {
                if (decoded.ToString().IndexOfAny(['\r', '\n', '\0']) >= 0)
                {
                    throw new FormatException("Unsupported CODEXLB_API_KEY value.");
                }

                entries.Add((offset, lineEnd < text.Length ? lineEnd + 1 : lineEnd, start, end - start, comment, decoded.ToString()));
            }

            offset = lineEnd < text.Length ? lineEnd + 1 : lineEnd;
        }

        return entries;
    }
}
