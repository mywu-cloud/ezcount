namespace LittleLedger.Core.Domain;

/// <summary>Permission modules (role_permissions.module).</summary>
public static class Modules
{
    public const string GeneralLedger = "gl";
    public const string Cashbook = "cashbook";
    public const string Sales = "sales";
    public const string Purchase = "purchase";
    public const string Inventory = "inventory";
    public const string EInvoice = "einvoice";
    public const string Payroll = "payroll";
    public const string Report = "report";
    public const string System = "system";

    public static readonly IReadOnlyList<string> All =
        [GeneralLedger, Cashbook, Sales, Purchase, Inventory, EInvoice, Payroll, Report, System];
}
