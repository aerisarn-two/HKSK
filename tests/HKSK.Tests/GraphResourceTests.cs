using HKSK.Havok;
using Xunit;

namespace HKSK.Tests;

public class GraphResourceTests
{
    [Theory]
    [InlineData("Graph.hkx")]
    [InlineData("Graph.HKT")]
    public void ResolutionPrecedesDecoding(string request)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string? Find() => HavokPath.ResolveGraphResource(folder.FullName, request);
            Assert.Null(Find());
            string pack = Path.Combine(folder.FullName, "graph.hkx");
            string tag = Path.Combine(folder.FullName, "graph.hkt");
            File.WriteAllBytes(pack, []);
            Assert.Equal(pack, Find(), ignoreCase: true);
            File.WriteAllBytes(tag, []);
            Assert.Equal(tag, Find(), ignoreCase: true);
            File.Delete(pack);
            Assert.Equal(tag, Find(), ignoreCase: true);
        }
        finally { folder.Delete(true); }
    }
}
