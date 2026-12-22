using System.Net;
using System.Net.Http.Headers;
using Lupira.Auth.Service.AspNetCore;
using Lupira.Testing.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace FlorenceApi.IntegrationTests;

/// <summary>Recognition and MCP admit only Authentik client-credentials tokens from an allowlisted client.</summary>
public sealed class ServiceAuthTests
{
    private const string Audience = "lupira-vision";
    private const string AllowedClient = "lupira-mtg-api-svc";

    private static WebApplicationFactory<Program> Factory() =>
        new FlorenceApiTestFactory().WithWebHostBuilder(b => b
            .UseSetting("Auth:Service:Authority", TestJwt.Issuer)
            .UseSetting("Auth:Service:Audience", Audience)
            .UseSetting("Auth:Service:AllowedClients:0", AllowedClient)
            .ConfigureTestServices(s => s.AddTestJwtValidation(ServiceAuthOptions.JwtSchemeName)));

    private static async Task<HttpStatusCode> SendAsync(
        WebApplicationFactory<Program> factory, HttpMethod method, string path, Action<HttpRequestHeaders> auth)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(method, path);
        auth(request.Headers);
        return (await client.SendAsync(request)).StatusCode;
    }

    private static Action<HttpRequestHeaders> Bearer(string token) =>
        h => h.Authorization = new AuthenticationHeaderValue("Bearer", token);

    [Fact]
    public async Task An_allowlisted_service_token_passes_the_gate()
    {
        using var factory = Factory();

        var status = await SendAsync(factory, HttpMethod.Get, "/options", Bearer(TestJwt.Mint(Audience, AllowedClient)));

        Assert.NotEqual(HttpStatusCode.Unauthorized, status);
        Assert.NotEqual(HttpStatusCode.Forbidden, status);
    }

    [Theory]
    [InlineData(Audience, "lupira-photo-api-svc")]
    [InlineData("lupira-gpt", AllowedClient)]
    public async Task A_token_from_an_unlisted_client_or_for_another_audience_is_401(string audience, string azp)
    {
        using var factory = Factory();

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            await SendAsync(factory, HttpMethod.Get, "/options", Bearer(TestJwt.Mint(audience, azp))));
    }

    [Fact]
    public async Task Mcp_admits_an_allowlisted_service_token()
    {
        using var factory = Factory();

        var status = await SendAsync(factory, HttpMethod.Post, "/mcp", Bearer(TestJwt.Mint(Audience, AllowedClient)));

        Assert.NotEqual(HttpStatusCode.Unauthorized, status);
        Assert.NotEqual(HttpStatusCode.Forbidden, status);
    }
}
