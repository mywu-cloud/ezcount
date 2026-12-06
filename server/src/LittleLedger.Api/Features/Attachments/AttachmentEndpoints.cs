using System.Security.Claims;
using LittleLedger.Api.Features.Receivables;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using static LittleLedger.Api.Features.Journal.JournalEntryEndpoints;

namespace LittleLedger.Api.Features.Attachments;

/// <summary>
/// 附件 for 收款單 (sales) and 傳票 (gl), B10. 簡易記帳 keeps its own routes in QuickEntryEndpoints.
/// Permissions follow the record: uploading needs the module's create right, reading its view right.
/// Void records take no new attachments, and nothing is added to a record dated in a closed month.
/// </summary>
public static class AttachmentEndpoints
{
    public static IEndpointRouteBuilder MapAttachmentEndpoints(this IEndpointRouteBuilder app)
    {
        var r = app.MapGroup("/api/v1/companies/{cid:guid}/receipts/{id:guid}/attachments").WithTags("Attachments");
        r.MapGet("/", (Guid cid, Guid id, ClaimsPrincipal p, SystemDbContext db, CompanyBooks books, CancellationToken ct) =>
            ListAsync(cid, id, Receipt, p, db, books, ct)).RequirePermission(Modules.Sales, PermissionAction.View);
        r.MapPost("/", (Guid cid, Guid id, HttpRequest rq, ClaimsPrincipal p, SystemDbContext db, CompanyBooks books, AuditWriter a, TimeProvider c, CancellationToken ct) =>
            UploadAsync(cid, id, Receipt, rq, p, db, books, a, c, ct)).RequirePermission(Modules.Sales, PermissionAction.Create);
        r.MapGet("/{aid:guid}", (Guid cid, Guid id, Guid aid, bool? inline, ClaimsPrincipal p, SystemDbContext db, CompanyBooks books, CancellationToken ct) =>
            DownloadAsync(cid, id, aid, inline, Receipt, p, db, books, ct)).RequirePermission(Modules.Sales, PermissionAction.View);

        var j = app.MapGroup("/api/v1/companies/{cid:guid}/journal-entries/{id:guid}/attachments").WithTags("Attachments");
        j.MapGet("/", (Guid cid, Guid id, ClaimsPrincipal p, SystemDbContext db, CompanyBooks books, CancellationToken ct) =>
            ListAsync(cid, id, Journal, p, db, books, ct)).RequirePermission(Modules.GeneralLedger, PermissionAction.View);
        j.MapPost("/", (Guid cid, Guid id, HttpRequest rq, ClaimsPrincipal p, SystemDbContext db, CompanyBooks books, AuditWriter a, TimeProvider c, CancellationToken ct) =>
            UploadAsync(cid, id, Journal, rq, p, db, books, a, c, ct)).RequirePermission(Modules.GeneralLedger, PermissionAction.Create);
        j.MapGet("/{aid:guid}", (Guid cid, Guid id, Guid aid, bool? inline, ClaimsPrincipal p, SystemDbContext db, CompanyBooks books, CancellationToken ct) =>
            DownloadAsync(cid, id, aid, inline, Journal, p, db, books, ct)).RequirePermission(Modules.GeneralLedger, PermissionAction.View);
        return app;
    }

    /// <summary>How to find the record that owns the attachments: its entity name, status and date.</summary>
    private sealed record Owner(string Entity, Func<Ctx, Guid, CancellationToken, Task<(EntryStatus Status, DateOnly Date)>> Load);

    private static readonly Owner Receipt = new(AttachmentStore.DocumentEntity, async (ctx, id, ct) =>
    {
        var d = await ReceiptEndpoints.LoadAsync(ctx.Book, id, ct, tracking: false);
        return (d.Status, d.DocDate);
    });

    private static readonly Owner Journal = new(AttachmentStore.JournalEntryEntity, async (ctx, id, ct) =>
    {
        var e = await LoadAsync(ctx, id, ct);
        return (e.Status, e.EntryDate);
    });

    private static async Task<IResult> ListAsync(Guid cid, Guid id, Owner owner, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        await owner.Load(ctx, id, ct);
        return Results.Ok(await AttachmentStore.ListAsync(ctx.Book, owner.Entity, id, ct));
    }

    private static async Task<IResult> UploadAsync(
        Guid cid, Guid id, Owner owner, HttpRequest request, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, CancellationToken ct)
    {
        var upload = await AttachmentStore.ReadAsync(request, ct);
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: true, ct);
        var (dto, created) = await BookTransactions.RunAsync(db, ctx.Book, async () =>
        {
            var (status, date) = await owner.Load(ctx, id, ct);
            if (status == EntryStatus.Void)
                throw new ApiException(StatusCodes.Status409Conflict, "DOCUMENT_VOID", "這筆記錄已作廢", "已作廢的記錄不能再加附件。");
            await EnsurePeriodOpenAsync(ctx, date, ct);
            return await AttachmentStore.AddAsync(ctx.Book, owner.Entity, id, upload, ctx.UserId, clock.GetUtcNow(), audit, cid, ct);
        }, ct);
        return created ? Results.Created($"{request.Path}/{dto.Id}", dto) : Results.Ok(dto);
    }

    private static async Task<IResult> DownloadAsync(
        Guid cid, Guid id, Guid aid, bool? inline, Owner owner, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, CancellationToken ct)
    {
        await using var ctx = await OpenAsync(cid, principal, db, books, forWrite: false, ct);
        await owner.Load(ctx, id, ct);
        return await AttachmentStore.DownloadAsync(ctx.Book, owner.Entity, id, aid, inline ?? false, ct);
    }
}
