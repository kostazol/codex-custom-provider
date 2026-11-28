using System.Text;

namespace OpencodeEtProxy.Storage;

public sealed record TextFileContent(string Text, Encoding Encoding, bool HasBom, bool HasFinalNewline)
{
    public static TextFileContent Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var offset = hasBom ? Encoding.UTF8.Preamble.Length : 0;
        var text = Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        return new TextFileContent(text, new UTF8Encoding(hasBom), hasBom, text.EndsWith('\n'));
    }

    public static TextFileContent Create(string text)
    {
        return new TextFileContent(text, new UTF8Encoding(false), false, text.EndsWith('\n'));
    }

    public byte[] GetBytes()
    {
        var body = Encoding.GetBytes(Text);
        if (!HasBom)
        {
            return body;
        }

        var preamble = Encoding.GetPreamble();
        var result = new byte[preamble.Length + body.Length];
        preamble.CopyTo(result, 0);
        body.CopyTo(result, preamble.Length);
        return result;
    }
}
