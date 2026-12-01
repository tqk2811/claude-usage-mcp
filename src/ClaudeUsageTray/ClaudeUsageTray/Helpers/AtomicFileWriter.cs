using System.Text;

namespace ClaudeUsageTray.Helpers;

/// <summary>
/// Writes a file by writing a temp file next to it and renaming that over the target, so readers never see a
/// half-written file. A symlinked path is resolved first and its target is written.
/// </summary>
public static class AtomicFileWriter
{
    private static readonly UTF8Encoding _utf8NoBom = new(false);

    /// <summary>The file to read and write: the link target when <paramref name="path"/> is a symlink, else the path itself.</summary>
    public static string ResolveTarget(string path)
    {
        FileInfo info = new(path);
        if (info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target)
            return target.FullName;
        return path;
    }

    /// <summary>Writes <paramref name="content"/> (UTF-8, no BOM) to <paramref name="path"/>, creating its folder.</summary>
    /// <param name="canCommit">Runs after the temp file is written and before the rename; returning <c>false</c> abandons the write.</param>
    /// <returns><c>false</c> when <paramref name="canCommit"/> refused (the target is untouched and the temp file removed).</returns>
    public static bool Write(string path, string content, Func<bool>? canCommit = null)
    {
        path = ResolveTarget(path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tempPath = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, _utf8NoBom);
            if (canCommit is not null && !canCommit())
                return false;
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
