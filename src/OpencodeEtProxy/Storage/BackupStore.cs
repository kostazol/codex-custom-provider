namespace OpencodeEtProxy.Storage;

public sealed class BackupStore
{
    public void Capture(string sourcePath, string backupPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath) ?? throw new InvalidOperationException("Некорректный backup path."));
        if (File.Exists(sourcePath))
        {
            File.Copy(sourcePath, backupPath, true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(backupPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        else if (File.Exists(backupPath))
        {
            File.Delete(backupPath);
        }
    }

    public void Restore(string backupPath, string targetPath, bool targetOriginallyExisted)
    {
        if (targetOriginallyExisted)
        {
            File.Copy(backupPath, targetPath, true);
        }
        else if (File.Exists(targetPath))
        {
            File.Delete(targetPath);
        }
    }
}
