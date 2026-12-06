using System.Security.Claims;
using LittleLedger.Api.Features.Accounts;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Validation;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Partners;

public sealed record PartnerInput(
    PartnerKind? Kind, string? Name, string? TaxId, string? Contact, string? Phone, string? Email, string? Address,
    int? PaymentTermsDays, bool? IsActive);

public sealed record PartnerDto(
    Guid Id, PartnerKind Kind, string Name, string? TaxId, string? Contact, string? Phone, string? Email, string? Address,
    int PaymentTermsDays, bool IsActive, int Version)
{
    public static PartnerDto From(Partner p) =>
        new(p.Id, p.Kind, p.Name, p.TaxId, p.Contact, p.Phone, p.Email, p.Address, p.PaymentTermsDays, p.IsActive, p.Version);
}

/// <summary>
/// 往來對象主檔 (04-api.md /partners). Master data: never counts toward the trial and is never
/// deleted (deactivate instead), since journal lines and receipts refer to it.
/// </summary>
public static class PartnerEndpoints
{
    public static IEndpointRouteBuilder MapPartnerEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/companies/{cid:guid}/partners").WithTags("Partners");
        g.MapGet("/", ListAsync).RequirePermission(Modules.Sales, PermissionAction.View);
        g.MapPost("/", CreateAsync).RequirePermission(Modules.Sales, PermissionAction.Update);
        g.MapPut("/{id:guid}", UpdateAsync).RequirePermission(Modules.Sales, PermissionAction.Update);
        return app;
    }

    private static async Task<IResult> ListAsync(Guid cid, SystemDbContext db, CompanyBooks books, bool? includeInactive, string? kind, CancellationToken ct)
    {
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct);
        var q = book.Partners.AsNoTracking();
        if (includeInactive != true) q = q.Where(p => p.IsActive);
        if (kind is not null)
        {
            if (!SnakeCase.TryParse<PartnerKind>(kind, out var k))
                throw new ApiException(StatusCodes.Status400BadRequest, "INVALID_QUERY", "查詢條件不正確", "kind 只能是 customer、vendor 或 both。");
            q = q.Where(p => p.Kind == k || p.Kind == PartnerKind.Both);
        }
        var list = await q.OrderBy(p => p.Name).ToListAsync(ct);
        return Results.Ok(list.Select(PartnerDto.From));
    }

    private static async Task<IResult> CreateAsync(
        Guid cid, PartnerInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpResponse response, CancellationToken ct)
    {
        var values = Validate(input);
        var userId = principal.RequiredUserId();
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        var partner = await BookTransactions.RunAsync(db, book, async () =>
        {
            await EnsureUniqueAsync(book, values.Name, values.TaxId, null, ct);
            var now = clock.GetUtcNow();
            var p = new Partner { Id = Guid.CreateVersion7(), CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId };
            Apply(p, values);
            book.Partners.Add(p);
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("create", "partner", p.Id.ToString(), null, PartnerDto.From(p), companyId: cid, userId: userId, ct: ct);
            return p;
        }, ct);
        Versioning.SetETag(response, partner.Version);
        return Results.Created($"/api/v1/companies/{cid}/partners/{partner.Id}", PartnerDto.From(partner));
    }

    private static async Task<IResult> UpdateAsync(
        Guid cid, Guid id, PartnerInput input, ClaimsPrincipal principal, SystemDbContext db, CompanyBooks books, AuditWriter audit,
        TimeProvider clock, HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        var expected = Versioning.RequireIfMatch(request);
        var values = Validate(input);
        var userId = principal.RequiredUserId();
        await using var book = await AccountEndpoints.OpenBookAsync(cid, db, books, ct, forWrite: true);
        var partner = await BookTransactions.RunAsync(db, book, async () =>
        {
            var p = await book.Partners.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiErrors.NotFound("往來對象");
            if (p.Version != expected) throw ApiErrors.VersionConflict();
            await EnsureUniqueAsync(book, values.Name, values.TaxId, id, ct);
            var before = PartnerDto.From(p);
            Apply(p, values);
            p.Version++;
            p.UpdatedAt = clock.GetUtcNow();
            p.UpdatedBy = userId;
            await book.SaveChangesAsync(ct);
            await audit.AppendAsync("update", "partner", id.ToString(), before, PartnerDto.From(p), companyId: cid, userId: userId, ct: ct);
            return p;
        }, ct);
        Versioning.SetETag(response, partner.Version);
        return Results.Ok(PartnerDto.From(partner));
    }

    private sealed record Values(PartnerKind Kind, string Name, string? TaxId, string? Contact, string? Phone, string? Email, string? Address, int Terms, bool IsActive);

    private static Values Validate(PartnerInput input)
    {
        var name = Validator.Clean(input.Name);
        var taxId = Validator.Clean(input.TaxId);
        var email = Validator.Clean(input.Email);
        var terms = input.PaymentTermsDays ?? 0;
        var v = new Validator()
            .Check(input.Kind is not null, "kind", "請選擇類別：客戶、廠商或兩者皆是。")
            .Required(name, "name", "名稱", 100)
            .Optional(input.Contact, "contact", "聯絡人", 60)
            .Optional(input.Phone, "phone", "電話", 30)
            .Optional(email, "email", "電子郵件", 254)
            .Optional(input.Address, "address", "地址", 200)
            .Check(terms is >= 0 and <= ReceivableRules.MaxPaymentTermsDays, "paymentTermsDays",
                $"收款天數請輸入 0 到 {ReceivableRules.MaxPaymentTermsDays} 天，例如月結 30 天填 30。");
        if (taxId is not null)
        {
            if (!taxId.All(char.IsAsciiDigit)) v.Add("taxId", "統一編號只能輸入數字。");
            else if (taxId.Length != 8)
                v.Add("taxId", taxId.Length < 8 ? $"統一編號應為 8 碼數字，目前只有 {taxId.Length} 碼" : $"統一編號應為 8 碼數字，目前有 {taxId.Length} 碼");
            else if (!TaxIdValidator.IsValid(taxId)) v.Add("taxId", "統一編號檢查碼不正確，請對照對方的發票或營業登記資料重新輸入。");
        }
        if (email is not null && (!email.Contains('@') || email.StartsWith('@') || email.EndsWith('@')))
            v.Add("email", "電子郵件格式不正確，例如 name@example.com。");
        v.ThrowIfInvalid();
        return new(input.Kind!.Value, name!, taxId, Validator.Clean(input.Contact), Validator.Clean(input.Phone), email,
            Validator.Clean(input.Address), terms, input.IsActive ?? true);
    }

    private static void Apply(Partner p, Values v)
    {
        p.Kind = v.Kind;
        p.Name = v.Name;
        p.TaxId = v.TaxId;
        p.Contact = v.Contact;
        p.Phone = v.Phone;
        p.Email = v.Email;
        p.Address = v.Address;
        p.PaymentTermsDays = v.Terms;
        p.IsActive = v.IsActive;
    }

    /// <summary>Same tax ID twice is almost always a duplicate; same name without a tax ID too.</summary>
    private static async Task EnsureUniqueAsync(CompanyDbContext book, string name, string? taxId, Guid? self, CancellationToken ct)
    {
        if (taxId is not null && await book.Partners.AnyAsync(p => p.TaxId == taxId && p.Id != self, ct))
            throw new ApiException(StatusCodes.Status409Conflict, "PARTNER_DUPLICATE", "往來對象重複",
                $"統一編號 {taxId} 已經建立過，請直接使用既有的資料。");
        if (taxId is null && await book.Partners.AnyAsync(p => p.Name == name && p.TaxId == null && p.Id != self, ct))
            throw new ApiException(StatusCodes.Status409Conflict, "PARTNER_DUPLICATE", "往來對象重複",
                $"已經有名為「{name}」的往來對象，請直接使用，或在名稱加上分店、地區以便區分。");
    }
}
