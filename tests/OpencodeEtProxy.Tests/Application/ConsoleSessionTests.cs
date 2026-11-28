using OpencodeEtProxy.Application;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.Tests.Application;

public sealed class ConsoleSessionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task Interactive_PausesForDefaultLaunchOrNonzeroResult_PreservesExitCode(int exitCode)
    {
        foreach (var args in new[] { Array.Empty<string>(), new[] { "status" } })
        {
            var reads = 0;
            var output = new StringWriter();
            var session = new ConsoleSession(false, false, () => { reads++; return string.Empty; }, output, new StringWriter());

            Assert.Equal(exitCode, await session.RunAsync(args, (_, _) => Task.FromResult(exitCode), CancellationToken.None));
            var expectedReads = args.Length == 0 || exitCode != 0 ? 1 : 0;
            Assert.Equal(expectedReads, reads);
            Assert.Equal(expectedReads == 1, output.ToString().Contains("Нажмите Enter"));
        }
    }

    [Theory]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("HELP")]
    public async Task Help_DoesNotPause(string argument)
    {
        var session = new ConsoleSession(false, false, () => throw new Xunit.Sdk.XunitException("Unexpected read"), new StringWriter(), new StringWriter());

        Assert.Equal(0, await session.RunAsync([argument], (_, _) => Task.FromResult(0), CancellationToken.None));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Redirected_NeverPausesForSuccessErrorsOrExceptions(bool inputRedirected, bool outputRedirected)
    {
        var output = new StringWriter();
        var session = new ConsoleSession(inputRedirected, outputRedirected, () => throw new Xunit.Sdk.XunitException("Unexpected read"), output, new StringWriter());
        foreach (var args in new[] { Array.Empty<string>(), new[] { "status" } })
        {
            Assert.Equal(0, await session.RunAsync(args, (_, _) => Task.FromResult(0), CancellationToken.None));
            Assert.Equal(5, await session.RunAsync(args, (_, _) => Task.FromResult(5), CancellationToken.None));
            Assert.Equal(1, await session.RunAsync(args, (_, _) => throw new IOException("secret"), CancellationToken.None));
            Assert.Equal(1, await session.RunAsync(args, (_, _) => throw new OperationCanceledException(), CancellationToken.None));
        }

        Assert.Equal(2, await session.RunAsync(["unknown"], (_, _) => throw new Xunit.Sdk.XunitException("Unexpected run"), CancellationToken.None));
        Assert.Equal(string.Empty, output.ToString());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("--url")]
    [InlineData("--unknown")]
    public async Task ParseError_PausesWithoutRunning_ReturnsInvalidArguments(string argument)
    {
        var reads = 0;
        var ran = false;
        var error = new StringWriter();
        var session = new ConsoleSession(false, false, () => { reads++; return string.Empty; }, new StringWriter(), error);

        Assert.Equal(ExitCodes.InvalidArguments, await session.RunAsync([argument], (_, _) => { ran = true; return Task.FromResult(0); }, CancellationToken.None));
        Assert.False(ran);
        Assert.Equal(1, reads);
        Assert.Contains("некорректные аргументы", error.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExceptionOrCancellation_PausesWithoutLoggingSecret(bool cancellation)
    {
        foreach (var args in new[] { Array.Empty<string>(), new[] { "install" } })
        {
            var reads = 0;
            var error = new StringWriter();
            var output = new StringWriter();
            var session = new ConsoleSession(false, false, () => { reads++; return string.Empty; }, output, error);
            using var source = new CancellationTokenSource();
            source.Cancel();

            Assert.Equal(ExitCodes.UnexpectedFailure, await session.RunAsync(args, (_, token) => { Assert.Equal(source.Token, token); return Task.FromException<int>(cancellation ? new OperationCanceledException("private-key", token) : new IOException("private-key")); }, source.Token));
            Assert.Equal(1, reads);
            Assert.DoesNotContain("private-key", output.ToString() + error.ToString());
            Assert.Contains(cancellation ? "отменена" : "не завершена", error.ToString());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task PauseEofOrUnavailableConsole_PreservesResult(int exitCode)
    {
        foreach (var reader in new Func<string?>[] { () => null, () => throw new IOException(), () => throw new InvalidOperationException(), () => throw new OperationCanceledException() })
        {
            var session = new ConsoleSession(false, false, reader, new StringWriter(), new StringWriter());

            Assert.Equal(exitCode, await session.RunAsync([], (_, _) => Task.FromResult(exitCode), CancellationToken.None));
        }
    }

    [Theory]
    [InlineData("pasted-actual-key")]
    [InlineData("edited-key")]
    [InlineData("")]
    [InlineData(" key with spaces ")]
    public void ReadApiKey_ReadsOneUnmodifiedLine_WarnsWithoutRepeatingKey(string key)
    {
        var reads = 0;
        var output = new StringWriter();
        var error = new StringWriter();
        var session = new ConsoleSession(false, false, () => { reads++; return key; }, output, error);

        Assert.Equal(key, session.ReadApiKey());
        Assert.Equal(1, reads);
        Assert.Equal("Внимание: API key будет виден при вводе." + Environment.NewLine + "codex-lb API key: ", output.ToString());
        Assert.Equal(string.Empty, error.ToString());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ReadApiKey_Redirected_RejectsWithoutReadingOrPrinting(bool inputRedirected, bool outputRedirected)
    {
        var output = new StringWriter();
        var session = new ConsoleSession(inputRedirected, outputRedirected, () => throw new Xunit.Sdk.XunitException("Unexpected read"), output, new StringWriter());

        Assert.Throws<InvalidOperationException>(() => session.ReadApiKey());
        Assert.Equal(string.Empty, output.ToString());
    }

    [Fact]
    public void ReadApiKey_Eof_RejectsInput()
    {
        var session = new ConsoleSession(false, false, () => null, new StringWriter(), new StringWriter());

        Assert.Throws<InvalidOperationException>(() => session.ReadApiKey());
    }
}
