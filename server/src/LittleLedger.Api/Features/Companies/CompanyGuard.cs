using LittleLedger.Api.Infrastructure;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Companies;

public static class CompanyGuard
{
    /// <summary>Restore-drill sandboxes may be looked at but never changed.</summary>
    public static async Task<Company> EnsureWritableAsync(SystemDbContext db, Guid cid, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        if (company.SandboxOf is not null) throw SandboxReadOnly();
        return company;
    }

    public static ApiException SandboxReadOnly() =>
        new(StatusCodes.Status409Conflict, "SANDBOX_READONLY", "沙盒帳套只能查詢",
            "這是還原演練用的沙盒帳套，不能修改。確認資料無誤後，如要讓備份內容生效，請到正式帳套執行「還原」。");
}
