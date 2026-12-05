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

    public static bool IsKnown(string module) => All.Contains(module);

    /// <summary>Names used in the UI and in error messages.</summary>
    public static string DisplayName(string module) => module switch
    {
        GeneralLedger => "總帳傳票",
        Cashbook => "收支記帳",
        Sales => "銷售與應收",
        Purchase => "採購與應付",
        Inventory => "庫存",
        EInvoice => "電子發票",
        Payroll => "薪資人事",
        Report => "報表",
        System => "系統管理",
        _ => module,
    };

    public static string DisplayName(PermissionAction action) => action switch
    {
        PermissionAction.View => "查詢",
        PermissionAction.Create => "新增",
        PermissionAction.Update => "修改",
        PermissionAction.Delete => "刪除",
        PermissionAction.Approve => "審核",
        PermissionAction.Post => "過帳",
        PermissionAction.Export => "匯出",
        _ => action.ToString(),
    };
}
