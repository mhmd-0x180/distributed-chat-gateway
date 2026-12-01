using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Chat.Integration.Tests;

public sealed class HealthEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public HealthEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Health_ReturnsOk()
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Status: {response.StatusCode}\nBody:\n{body}");
        Assert.Contains("\"status\":\"ok\"", body);
    }
}
