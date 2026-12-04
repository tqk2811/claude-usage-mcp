namespace ClaudeUsageTray.UI.Helpers;

/// <summary>
/// The project folder of a working directory: the nearest folder upward holding <c>.git</c> (a folder, or a file in a
/// worktree/submodule). A session that <c>cd</c>s into a subfolder (a test project, <c>bin\...\net10.0</c>) keeps its
/// project name this way.
/// </summary>
public static class ProjectRoot
{
    /// <summary>The git root above <paramref name="cwd"/>, or <paramref name="cwd"/> itself when there is none.</summary>
    public static string Find(string cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd))
            return cwd;
        try
        {
            for (DirectoryInfo? dir = new(cwd); dir is not null; dir = dir.Parent)
            {
                string git = Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git))
                    return dir.FullName;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                                       or NotSupportedException or System.Security.SecurityException)
        {
            // An odd path: fall back to the working directory.
        }
        return cwd;
    }
}
