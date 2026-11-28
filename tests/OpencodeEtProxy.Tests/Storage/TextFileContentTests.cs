using System.Text;
using OpencodeEtProxy.Storage;

namespace OpencodeEtProxy.Tests.Storage;

public sealed class TextFileContentTests
{
    [Fact]
    public void ReadAndGetBytes_PreservesUtf8BomAndLineEndings()
    {
        var path = Path.GetTempFileName();
        var source = Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes("{}\r\n")).ToArray();
        try
        {
            File.WriteAllBytes(path, source);

            var content = TextFileContent.Read(path);

            Assert.True(content.HasBom);
            Assert.True(content.HasFinalNewline);
            Assert.Equal(source, content.GetBytes());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
