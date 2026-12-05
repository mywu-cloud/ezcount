using System.Net;
using System.Net.Http.Json;
using LittleLedger.Api;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LittleLedger.Api.Tests;

public class HealthEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Health_returns_ok_with_product_name()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(HealthEndpoints.Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(body);
        Assert.Equal("ok", body.Status);
        Assert.Equal("小帳房", body.Product);
    }
}
