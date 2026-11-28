using System.Text;
using OpencodeEtProxy.Storage;

namespace OpencodeEtProxy.Tests.Storage;

public sealed class AtomicFileWriterTests
{
    [Fact]
    public void Write_ExistingFile_ReplacesContentWithoutTemporaryFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"OpencodeEtProxy-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "config.json");
        try
        {
            File.WriteAllText(path, "old");

            new AtomicFileWriter().Write(path, Encoding.UTF8.GetBytes("new"));

            Assert.Equal("new", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
