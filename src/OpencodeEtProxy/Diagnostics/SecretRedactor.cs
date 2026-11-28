namespace OpencodeEtProxy.Diagnostics;

public static class SecretRedactor
{
    public static string Redact(string value, string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return value;
        }

        return value.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
    }
}
