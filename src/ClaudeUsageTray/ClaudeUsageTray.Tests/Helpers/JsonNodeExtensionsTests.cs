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

    [Fact]
    public void GetBoolOrNull_AndGetInt64_AreNullWhenAbsentOrOtherType()
    {
        JsonObject obj = JsonNode.Parse("""{"t":true,"n":1798748220000,"d":2.0,"f":1.5,"s":"1"}""")!.AsObject();
        Assert.True(obj.GetBoolOrNull("t"));
        Assert.Null(obj.GetBoolOrNull("n"));
        Assert.Equal(1798748220000, obj.GetInt64("n"));
        Assert.Equal(2, obj.GetInt64("d"));
        Assert.Null(obj.GetInt64("f"));
        Assert.Null(obj.GetInt64("s"));
        Assert.Null(obj.GetInt64("missing"));
    }
}
