namespace OpencodeEtProxy.Storage;

public sealed class AtomicFileWriter
{
    public void Write(string path, byte[] content)
    {
        Write(path, content, false);
    }

    public void Write(string path, byte[] content, bool secure)
    {
        var directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException($"Не удалось определить каталог: {path}");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 4096, Options = FileOptions.WriteThrough };
            if (secure && !OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporaryPath, options))
            {
                if (secure)
                {
                    new SecureStorage().ProtectFile(temporaryPath);
                }

                stream.Write(content);
                stream.Flush(true);
            }

            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
