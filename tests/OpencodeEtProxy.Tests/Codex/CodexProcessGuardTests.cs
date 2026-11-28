using OpencodeEtProxy.Codex;

namespace OpencodeEtProxy.Tests.Codex;

[Collection("Codex environment")]
public sealed class CodexProcessGuardTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DirectMethods_BlockWithoutWrites_IncludingNoOp(bool uninstall, bool running)
    {
        var home = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var endpoint = new Uri("https://example.test/backend-api/codex");
        var blocked = false;
        var checker = new CodexProcessChecker(() => blocked ? [new(running ? "codex" : "", running ? true : null)] : []);
        var writes = 0;
        var configurator = new CodexConfigurator(_ => writes++, processChecker: checker);
        try
        {
            configurator.Configure(home, endpoint, "secret");
            var snapshot = Directory.GetFiles(home, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            writes = 0;
            blocked = true;
            var error = Assert.Throws<CodexProcessException>(() =>
            {
                if (uninstall)
                {
                    configurator.Uninstall(home);
                }
                else
                {
                    configurator.Configure(home, endpoint, "secret");
                }
            });
            Assert.Equal(running, error.Running);
            Assert.Equal(0, writes);
            Assert.Equal(snapshot.Count, Directory.GetFiles(home, "*", SearchOption.AllDirectories).Length);
            foreach (var item in snapshot)
            {
                Assert.Equal(item.Value, File.ReadAllBytes(item.Key));
            }

            Assert.True(configurator.Status(home, endpoint));
        }
        finally
        {
            Directory.Delete(home, true);
        }
    }

    [Fact]
    public void MissingHome_UninstallStillRequiresStop()
    {
        var home = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var configurator = new CodexConfigurator(processChecker: new CodexProcessChecker(() => [new("codex", true)]));
        Assert.Throws<CodexProcessException>(() => configurator.Uninstall(home));
        Assert.False(Directory.Exists(home));
    }
}
