using LittleLedger.Api.Features.Trial;
using LittleLedger.Api.Security;
using LittleLedger.Core.Trial;
using Microsoft.AspNetCore.SignalR;

namespace LittleLedger.Api.Realtime;

/// <summary>
/// Real-time notifications (04-api.md SignalR /hubs/notify, grouped by company). A client
/// calls JoinCompany for the company it has open; membership is checked on the server.
/// Browsers cannot set headers on WebSockets, so tokens may come as access_token /
/// sidecar_token query parameters on /hubs paths.
/// </summary>
public sealed class NotifyHub(PermissionService permissions) : Hub
{
    public const string Path = "/hubs/notify";

    public static string Group(Guid companyId) => $"company:{companyId:N}";

    public async Task JoinCompany(Guid companyId)
    {
        var userId = Context.User?.UserId() ?? throw new HubException("請先登入。");
        if (!await permissions.IsMemberAsync(userId, companyId))
            throw new HubException("您沒有這家公司的權限。");
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(companyId));
    }

    public Task LeaveCompany(Guid companyId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(companyId));
}

public static class NotifyEvents
{
    public const string TrialUpdated = "trial.updated";
}

/// <summary>Sends events to everyone who has a company open. Failures never affect the request.</summary>
public sealed class Notifier(IHubContext<NotifyHub> hub, ILogger<Notifier> logger)
{
    public async Task TrialUpdatedAsync(Guid companyId, TrialStatus status)
    {
        try
        {
            await hub.Clients.Group(NotifyHub.Group(companyId)).SendAsync(NotifyEvents.TrialUpdated, TrialStatusDto.From(status));
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not send {Event} for company {CompanyId}", NotifyEvents.TrialUpdated, companyId);
        }
    }
}
