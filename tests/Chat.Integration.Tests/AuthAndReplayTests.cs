using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Chat.Contracts;
using Chat.Infrastructure.InMemory;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Chat.Integration.Tests;

public sealed class AuthAndReplayTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public AuthAndReplayTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
    }

    [Fact]
    public async Task ReplayEndpoint_RequiresJwt_AndEnforcesMembership()
    {
        using var client = _factory.CreateClient();
        var url = $"/conversations/{InMemoryMembershipStore.DemoDmConversationId}/messages?afterSeq=0&limit=10";

        // 1. Unauthenticated request must fail with 401
        var unauth = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // 2. Member (Alice) receives 200 OK
        var aliceTokenResp = await client.PostAsJsonAsync("/dev/token", new DevTokenRequest
        {
            UserId = InMemoryMembershipStore.AliceId,
            Name = "Alice"
        });
        Assert.Equal(HttpStatusCode.OK, aliceTokenResp.StatusCode);
        var aliceAuth = await aliceTokenResp.Content.ReadFromJsonAsync<DevTokenResponse>();
        Assert.NotNull(aliceAuth);
        Assert.False(string.IsNullOrWhiteSpace(aliceAuth!.AccessToken));

        using var aliceReq = new HttpRequestMessage(HttpMethod.Get, url);
        aliceReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", aliceAuth.AccessToken);
        var aliceReplay = await client.SendAsync(aliceReq);
        Assert.Equal(HttpStatusCode.OK, aliceReplay.StatusCode);

        // 3. Non-member receives 403 Forbidden
        var outsiderTokenResp = await client.PostAsJsonAsync("/dev/token", new DevTokenRequest
        {
            UserId = Guid.NewGuid(),
            Name = "Outsider"
        });
        var outsiderAuth = await outsiderTokenResp.Content.ReadFromJsonAsync<DevTokenResponse>();

        using var outsiderReq = new HttpRequestMessage(HttpMethod.Get, url);
        outsiderReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outsiderAuth!.AccessToken);
        var outsiderReplay = await client.SendAsync(outsiderReq);
        Assert.Equal(HttpStatusCode.Forbidden, outsiderReplay.StatusCode);
    }
}
