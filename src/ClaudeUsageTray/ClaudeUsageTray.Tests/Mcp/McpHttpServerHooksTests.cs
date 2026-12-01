using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Mcp;
using ClaudeUsageTray.Usage;

namespace ClaudeUsageTray.Tests.Mcp;

public sealed class McpHttpServerHooksTests : IDisposable
{
    private readonly string _logDir = Path.Combine(Path.GetTempPath(), "cut-tests-" + Guid.NewGuid().ToString("N"));
    private readonly UsageProvider _usage = new(new UsageApiClient(new CredentialReader()));
    private readonly BlockingCollection<byte[]> _hooks = [];
    private readonly McpHttpServer _server;
    private readonly HttpClient _client = new();
    private readonly int _port = GetFreePort();

    public McpHttpServerHooksTests()
    {
        _server = new McpHttpServer(new McpRequestHandler(_usage), _hooks.Add, new FileLogger(_logDir));
        _server.Start(_port);
    }

    public void Dispose()
    {
        _server.Dispose();
        _client.Dispose();
        _usage.Dispose();
        try { Directory.Delete(_logDir, true); } catch { }
    }

    private static int GetFreePort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task<HttpResponseMessage> PostAsync(string path, string body, string? origin = null)
    {
        HttpRequestMessage request = new(HttpMethod.Post, $"http://127.0.0.1:{_port}{path}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        return await _client.SendAsync(request);
    }

    [Fact]
    public async Task Hook_Returns200Empty_AndHandsBodyOver()
    {
        HttpResponseMessage response = await PostAsync("/hooks", """{"session_id":"s"}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.True(_hooks.TryTake(out byte[]? body, TimeSpan.FromSeconds(5)));
        Assert.Equal("""{"session_id":"s"}""", Encoding.UTF8.GetString(body!));
    }

    [Fact]
    public async Task Hook_FromForeignOrigin_IsRefused()
    {
        HttpResponseMessage response = await PostAsync("/hooks", "{}", "http://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_hooks);
    }

    [Fact]
    public async Task Hook_TooLarge_IsRefused()
    {
        HttpResponseMessage response = await PostAsync("/hooks", new string('x', 1024 * 1024 + 1));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_hooks);
    }

    [Fact]
    public async Task Hook_WithSourceQuery_IsStillAHook()
    {
        HttpResponseMessage response = await PostAsync("/hooks?source=claude-usage-tray", "{}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(_hooks.TryTake(out _, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task UnknownPath_Is404()
    {
        HttpResponseMessage response = await PostAsync("/other", "{}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void BuildHooksUrl_IsLoopbackHooksPathWithTrayMarker()
        => Assert.Equal("http://127.0.0.1:52417/hooks?source=claude-usage-tray", McpHttpServer.BuildHooksUrl(52417));
}
