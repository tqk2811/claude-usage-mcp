using System.Text.Json.Nodes;
using ClaudeUsageTray.Helpers;

namespace ClaudeUsageTray.Tests.Helpers;

public sealed class JsonNodeExtensionsTests
{
    private static readonly JsonObject _obj = JsonNode.Parse("""{"s":"x","n":1,"t":true,"f":false}""")!.AsObject();

    [Fact]
    public void GetString_ReturnsStringOrNull()
    {
        Assert.Equal("x", _obj.GetString("s"));
        Assert.Null(_obj.GetString("n"));
        Assert.Null(_obj.GetString("missing"));
        Assert.Null(((JsonObject?)null).GetString("s"));
    }

    [Fact]
    public void GetBool_IsTrueOnlyForJsonTrue()
    {
        Assert.True(_obj.GetBool("t"));
        Assert.False(_obj.GetBool("f"));
        Assert.False(_obj.GetBool("s"));
        Assert.False(_obj.GetBool("missing"));
        Assert.False(((JsonObject?)null).GetBool("t"));
    }
}
