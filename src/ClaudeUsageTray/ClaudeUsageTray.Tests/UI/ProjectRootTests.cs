using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.Tests.UI;

public sealed class ProjectRootTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ProjectRootTests-" + Guid.NewGuid().ToString("N"));

    public ProjectRootTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Subfolder_ResolvesToFolderWithGitDirectory()
    {
        string repo = Path.Combine(_root, "RuneHolderAffiliate");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        string deep = Path.Combine(repo, "src", "App.IntegrationTests", "bin", "Debug", "net10.0");
        Directory.CreateDirectory(deep);
        Assert.Equal(repo, ProjectRoot.Find(deep));
    }

    [Fact]
    public void GitFile_OfWorktree_CountsAsRoot()
    {
        string worktree = Path.Combine(_root, "wt");
        Directory.CreateDirectory(Path.Combine(worktree, "sub"));
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: elsewhere");
        Assert.Equal(worktree, ProjectRoot.Find(Path.Combine(worktree, "sub")));
    }

    [Fact]
    public void NoGitAbove_KeepsWorkingDirectory()
    {
        string plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);
        // Assumes the temp folder is not inside a git repository.
        Assert.Equal(plain, ProjectRoot.Find(plain));
    }
}
