using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Tests.Support;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Tests.Files;

public sealed class FileRootsTests : IDisposable
{
    private readonly TempFolder folder = new();

    public void Dispose() => this.folder.Dispose();

    [Fact]
    public void WithNoRootEveryPathIsAllowed()
    {
        var roots = new FileRoots([]);

        Assert.False(roots.IsRestricted);
        Assert.Equal(Path.GetFullPath("anything/at/all"), roots.Allow("anything/at/all", "file"));
    }

    [Fact]
    public void APathUnderARootIsAllowedWhetherOrNotItExists()
    {
        var inside = this.folder.Write("inside/data.bin", [1]);
        var roots = new FileRoots([this.folder.Path]);

        Assert.True(roots.IsRestricted);
        Assert.EndsWith("data.bin", roots.Allow(inside, "file"));
        Assert.EndsWith("later.bin", roots.Allow(Path.Combine(this.folder.Path, "later.bin"), "file"));
    }

    [Fact]
    public void APathOutsideEveryRootIsAToolErrorNamingTheArgumentAndTheRoots()
    {
        var roots = new FileRoots([Path.Combine(this.folder.Path, "allowed")]);
        Directory.CreateDirectory(Path.Combine(this.folder.Path, "allowed"));

        var error = Assert.Throws<McpException>(() => roots.Allow(Path.Combine(this.folder.Path, "other.bin"), "spec_file"));

        Assert.Contains("'spec_file'", error.Message);
        Assert.Contains("outside", error.Message);
        Assert.Contains("allowed", error.Message);
    }

    [Fact]
    public void ASiblingWhoseNameStartsWithTheRootsNameIsNotUnderIt()
    {
        Directory.CreateDirectory(Path.Combine(this.folder.Path, "data"));
        Directory.CreateDirectory(Path.Combine(this.folder.Path, "data-private"));
        var roots = new FileRoots([Path.Combine(this.folder.Path, "data")]);

        Assert.Throws<McpException>(() => roots.Allow(Path.Combine(this.folder.Path, "data-private", "secret.bin"), "file"));
    }

    [Fact]
    public void DotDotThatLeavesARootIsRefusedAndDotDotThatStaysIsAllowed()
    {
        Directory.CreateDirectory(Path.Combine(this.folder.Path, "root", "sub"));
        this.folder.Write("outside.bin", [1]);
        var roots = new FileRoots([Path.Combine(this.folder.Path, "root")]);

        Assert.Throws<McpException>(() => roots.Allow(Path.Combine(this.folder.Path, "root", "..", "outside.bin"), "file"));
        Assert.Throws<McpException>(() => roots.Allow(Path.Combine(this.folder.Path, "root", "sub", "..", "..", "outside.bin"), "file"));
        Assert.EndsWith("a.bin", roots.Allow(Path.Combine(this.folder.Path, "root", "sub", "..", "a.bin"), "file"));
    }

    [Fact]
    public void ASymbolicLinkInsideARootThatLeadsOutIsRefused()
    {
        var outside = this.folder.Write("outside/secret.bin", [1]);
        Directory.CreateDirectory(Path.Combine(this.folder.Path, "root"));
        var fileLink = Path.Combine(this.folder.Path, "root", "link.bin");
        var directoryLink = Path.Combine(this.folder.Path, "root", "linked");
        if (!TryLink(fileLink, outside, directory: false) || !TryLink(directoryLink, Path.Combine(this.folder.Path, "outside"), directory: true))
        {
            // Windows without the privilege to make a link: nothing to test there.
            return;
        }

        var roots = new FileRoots([Path.Combine(this.folder.Path, "root")]);

        Assert.Throws<McpException>(() => roots.Allow(fileLink, "file"));
        Assert.Throws<McpException>(() => roots.Allow(Path.Combine(directoryLink, "secret.bin"), "file"));
    }

    [Fact]
    public void ASymbolicLinkInsideARootThatStaysInsideIsAllowed()
    {
        var target = this.folder.Write("root/real.bin", [1]);
        var link = Path.Combine(this.folder.Path, "root", "alias.bin");
        if (!TryLink(link, target, directory: false))
        {
            return;
        }

        var roots = new FileRoots([Path.Combine(this.folder.Path, "root")]);

        Assert.EndsWith("real.bin", roots.Allow(link, "file"));
    }

    [Fact]
    public void ARootThatIsItselfALinkJudgesPathsByWhereItLeads()
    {
        var target = this.folder.Write("real/data.bin", [1]);
        var link = Path.Combine(this.folder.Path, "alias");
        if (!TryLink(link, Path.Combine(this.folder.Path, "real"), directory: true))
        {
            return;
        }

        var roots = new FileRoots([link]);

        Assert.EndsWith("data.bin", roots.Allow(Path.Combine(link, "data.bin"), "file"));
        Assert.EndsWith("data.bin", roots.Allow(target, "file"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AnEmptyPathIsAToolError(string path)
    {
        Assert.Throws<McpException>(() => new FileRoots([]).Allow(path, "file"));
    }

    private static bool TryLink(string link, string target, bool directory)
    {
        try
        {
            if (directory)
            {
                Directory.CreateSymbolicLink(link, target);
            }
            else
            {
                File.CreateSymbolicLink(link, target);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
