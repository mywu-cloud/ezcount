using LittleLedger.Core.Accounting;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Data.CompanyDb;

/// <summary>會計科目 (03-data-model.md accounts). Only detail accounts (is_postable) take journal lines.</summary>
public sealed class Account : Tracked, IAccountInfo
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public AccountCategory Category { get; set; }
    public Guid? ParentId { get; set; }
    public bool IsPostable { get; set; }
    public Side NormalSide { get; set; }
    public bool IsActive { get; set; } = true;
}
