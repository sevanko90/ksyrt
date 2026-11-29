using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Listing;
using Ksyrt.Mcp.Sessions;
using Ksyrt.Mcp.Tests.Support;

namespace Ksyrt.Mcp.Tests.Listing;

public class GalleryListingTests
{
    [Fact]
    public void PngListedToDepthTwoIsTheCommittedText()
    {
        // A change to how a format reads, or to how a node is written, is a diff of this file in review.
        using var session = Session.Open("t1", new FileRoots([]), Gallery.Sample("png"), Gallery.Spec("image/png.ksy"), null, null);
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Listing", "Expected", "png-depth-2.txt"));

        var listing = Queries.List(session, null, 2, 0, Limits.DefaultTake, CancellationToken.None);

        Assert.Equal(expected.ReplaceLineEndings("\n").TrimEnd('\n'), listing);
    }
}
