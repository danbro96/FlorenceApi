using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FlorenceApi.IntegrationTests;

/// <summary>The agent MCP surface is mounted, gated by the same service policy as REST, and LAN-only.</summary>
public sealed class McpTests(FlorenceApiTestFactory factory) : IClassFixture<FlorenceApiTestFactory>
{
    [Fact]
    public async Task Mcp_without_a_token_is_unauthorized()
    {
        var resp = await factory.CreateClient().PostAsJsonAsync("/mcp", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Mcp_through_the_tunnel_is_not_found()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("CF-Ray", "test");

        var resp = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }
}
