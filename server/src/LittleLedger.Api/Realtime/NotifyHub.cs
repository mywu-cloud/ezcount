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
    public const string DocumentLocked = "document.locked";
    public const string DocumentUnlocked = "document.unlocked";
    public const string DocumentChanged = "document.changed";
    public const string PeriodClosing = "period.closing";
    public const string PeriodClosed = "period.closed";
    public const string PeriodReopened = "period.reopened";
}

/// <summary>period.closing／closed／reopened payload; period is YYYY-MM.</summary>
public sealed record PeriodEvent(string Period, Guid UserId, string DisplayName);

/// <summary>document.locked／unlocked／changed payload.</summary>
public sealed record DocumentEvent(Guid DocumentId, Guid? UserId, string? DisplayName, DateTimeOffset? LockExpiresAt);

/// <summary>Sends events to everyone who has a company open. Failures never affect the request.</summary>
public sealed class Notifier(IHubContext<NotifyHub> hub, ILogger<Notifier> logger)
{
    public Task TrialUpdatedAsync(Guid companyId, TrialStatus status) =>
        SendAsync(companyId, NotifyEvents.TrialUpdated, TrialStatusDto.From(status));

    public Task PeriodAsync(Guid companyId, string eventName, PeriodEvent payload) => SendAsync(companyId, eventName, payload);

    public Task DocumentAsync(Guid companyId, string eventName, DocumentEvent payload) => SendAsync(companyId, eventName, payload);

    private async Task SendAsync(Guid companyId, string eventName, object payload)
    {
        try
        {
            await hub.Clients.Group(NotifyHub.Group(companyId)).SendAsync(eventName, payload);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not send {Event} for company {CompanyId}", eventName, companyId);
        }
    }
}
