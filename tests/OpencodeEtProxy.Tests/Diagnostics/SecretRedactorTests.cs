using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.Tests.Diagnostics;

public sealed class SecretRedactorTests
{
    [Fact]
    public void Redact_SecretPresent_RemovesEveryOccurrence()
    {
        var result = SecretRedactor.Redact("Bearer secret and secret", "secret");

        Assert.Equal("Bearer [REDACTED] and [REDACTED]", result);
    }
}
