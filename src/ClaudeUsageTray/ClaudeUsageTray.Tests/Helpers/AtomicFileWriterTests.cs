using ClaudeUsageTray.Helpers;

namespace ClaudeUsageTray.Tests.Helpers;

public sealed class AtomicFileWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Write_CreatesFolderAndWritesUtf8WithoutBom()
    {
        string path = Path.Combine(_dir, "a", "b.json");
        Assert.True(AtomicFileWriter.Write(path, "héllo"));
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal("héllo", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void Write_ReplacesExistingFile()
    {
        string path = Path.Combine(_dir, "f.txt");
        AtomicFileWriter.Write(path, "one");
        AtomicFileWriter.Write(path, "two");
        Assert.Equal("two", File.ReadAllText(path));
    }

    [Fact]
    public void Write_CanCommitFalse_LeavesTargetAndRemovesTempFile()
    {
        string path = Path.Combine(_dir, "f.txt");
        AtomicFileWriter.Write(path, "old");
        bool tempExistedDuringCheck = false;
        Assert.False(AtomicFileWriter.Write(path, "new", () =>
        {
            tempExistedDuringCheck = Directory.GetFiles(_dir, "*.tmp").Length == 1;
            return false;
        }));
        Assert.True(tempExistedDuringCheck);
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void Write_ThroughSymlink_WritesTheTargetAndKeepsTheLink()
    {
        Directory.CreateDirectory(_dir);
        string real = Path.Combine(_dir, "real.txt");
        string link = Path.Combine(_dir, "link.txt");
        File.WriteAllText(real, "old");
        try
        {
            File.CreateSymbolicLink(link, real);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return; // symlinks need developer mode or elevation on Windows
        }
        Assert.True(AtomicFileWriter.Write(link, "new"));
        Assert.Equal("new", File.ReadAllText(real));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }
}
