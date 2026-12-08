namespace ThixDesk.Core.Infrastructure;

/// <summary>Writes a file so that a crash never leaves half of it: a temporary file first, then it replaces the old one.</summary>
internal static class AtomicFile
{
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, text);
        File.Move(temporaryPath, path, overwrite: true);
    }
}
