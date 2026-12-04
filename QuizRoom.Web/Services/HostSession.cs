using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace QuizRoom.Web.Services;

/// <summary>
/// Claims context for a Blazor Server circuit. HttpContext is not guaranteed to be
/// available after the initial SignalR handshake, so layouts populate this scoped state.
/// </summary>
public sealed class HostSession
{
    public int? HostId { get; set; }

    public void Initialize(ClaimsPrincipal? user)
    {
        var value = user?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (int.TryParse(value, out var id))
            HostId = id;
    }
}
