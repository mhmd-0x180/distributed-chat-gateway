using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace Chat.Api.Auth;

/// <summary>
/// Resolves SignalR UserIdentifier from authenticated JWT claims regardless of inbound claim mapping.
/// </summary>
public sealed class SubClaimUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection)
    {
        return connection.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
               ?? connection.User?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
    }
}
