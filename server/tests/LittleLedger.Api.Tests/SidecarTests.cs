using System.Net;
using LittleLedger.Api;
using LittleLedger.Api.Sidecar;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LittleLedger.Api.Tests;

public class SidecarTests(ApiFactory baseFactory)
    : IClassFixture<ApiFactory>
{
    private const string Token = "test-token-123";

    private WebApplicationFactory<Program> SidecarFactory() =>
        baseFactory.WithWebHostBuilder(b => b
            .UseSetting("Sidecar:Enabled", "true")
            .UseSetting("Sidecar:Token", Token));

    [Fact]
    public async Task Request_without_token_is_rejected_with_401()
    {
        using var client = SidecarFactory().CreateClient();

        var response = await client.GetAsync(HealthEndpoints.Path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("UNAUTHENTICATED", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Request_with_wrong_token_is_rejected()
    {
        using var client = SidecarFactory().CreateClient();
        client.DefaultRequestHeaders.Add(SidecarOptions.TokenHeader, "wrong");

        var response = await client.GetAsync(HealthEndpoints.Path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Request_with_token_succeeds()
    {
        using var client = SidecarFactory().CreateClient();
        client.DefaultRequestHeaders.Add(SidecarOptions.TokenHeader, Token);

        var response = await client.GetAsync(HealthEndpoints.Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("tauri://localhost")]
    [InlineData("http://tauri.localhost")]
    public async Task Cors_preflight_from_the_webview_is_allowed(string origin)
    {
        using var client = SidecarFactory().CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, HealthEndpoints.Path);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", SidecarOptions.TokenHeader);

        var response = await client.SendAsync(request);

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal(origin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task Cors_preflight_from_other_origins_gets_no_allow_header()
    {
        using var client = SidecarFactory().CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, HealthEndpoints.Path);
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add("Access-Control-Request-Method", "GET");

        var response = await client.SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public void Generated_tokens_are_long_and_unique()
    {
        var a = SidecarHosting.NewToken();
        var b = SidecarHosting.NewToken();
        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 43);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
    }

    [Fact]
    public async Task Token_in_the_query_string_is_accepted_only_for_hubs()
    {
        using var client = SidecarFactory().CreateClient();

        var api = await client.GetAsync($"{HealthEndpoints.Path}?sidecar_token={Token}");
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);

        // Past the sidecar check, the hub itself still requires a signed-in user.
        var hub = await client.PostAsync($"/hubs/notify/negotiate?negotiateVersion=1&sidecar_token={Token}", null);
        Assert.Equal(HttpStatusCode.Unauthorized, hub.StatusCode);
        Assert.NotEqual("UNAUTHENTICATED_SIDECAR", (await hub.Content.ReadAsStringAsync()));
        var noToken = await client.PostAsync("/hubs/notify/negotiate?negotiateVersion=1", null);
        Assert.Contains("無法驗證連線來源", await noToken.Content.ReadAsStringAsync());
        Assert.DoesNotContain("無法驗證連線來源", await hub.Content.ReadAsStringAsync());
    }
}
