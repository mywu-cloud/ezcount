using LittleLedger.Core.Domain;

namespace LittleLedger.Core.Security;

public sealed record BuiltInRole(Guid Id, string Name, string Description, IReadOnlyList<(string Module, PermissionAction Action)> Permissions);

/// <summary>
/// The 7 default roles and their permission matrix, transcribed from 05-ui-spec.md
/// 「預設角色與權限矩陣」. Each 7-character string is view, create, update, delete,
/// approve, post, export. Ids are fixed so seed data and migrations stay stable.
/// </summary>
public static class BuiltInRoles
{
    public static readonly Guid AdministratorId = new("0193a000-0000-7000-8000-000000000001");
    public static readonly Guid ChiefAccountantId = new("0193a000-0000-7000-8000-000000000002");
    public static readonly Guid AccountantId = new("0193a000-0000-7000-8000-000000000003");
    public static readonly Guid SalesId = new("0193a000-0000-7000-8000-000000000004");
    public static readonly Guid PurchasingId = new("0193a000-0000-7000-8000-000000000005");
    public static readonly Guid HumanResourcesId = new("0193a000-0000-7000-8000-000000000006");
    public static readonly Guid AuditorId = new("0193a000-0000-7000-8000-000000000007");

    /// <summary>Matrix column order (the 8 modules shown in the UI spec).</summary>
    private static readonly string[] MatrixModules =
    [
        Modules.GeneralLedger, Modules.Cashbook, Modules.Sales, Modules.Purchase,
        Modules.Inventory, Modules.EInvoice, Modules.Payroll, Modules.Report,
    ];

    public static readonly IReadOnlyList<BuiltInRole> All =
    [
        WithSystem(AdministratorId, "系統管理員", "所有模組的全部權限，含系統設定、使用者與權限", system: "1111111",
            "1111111", "1111111", "1111111", "1111111", "1111111", "1111111", "1111111", "1111111"),
        Create(ChiefAccountantId, "會計主管", "總帳與收支全部權限，其他模組查詢與審核",
            "1111111", "1111111", "1000111", "1000111", "1000001", "1000101", "1000000", "1000001"),
        Create(AccountantId, "會計人員", "輸入與修改傳票、收支記帳",
            "1110001", "1110000", "1000000", "1000000", "1000000", "1000000", "0000000", "1000001"),
        Create(SalesId, "業務／門市", "銷售與應收、開立電子發票",
            "0000000", "0000000", "1110000", "0000000", "0000000", "1100000", "0000000", "1000000"),
        Create(PurchasingId, "採購／倉管", "採購與應付、庫存",
            "0000000", "0000000", "0000000", "1110000", "1111000", "0000000", "0000000", "1000000"),
        Create(HumanResourcesId, "人資", "薪資人事",
            "0000000", "0000000", "0000000", "0000000", "0000000", "0000000", "1111001", "1000000"),
        WithSystem(AuditorId, "查帳者（唯讀）", "唯讀查詢與匯出，不含薪資；可查詢稽核日誌", system: "1000000",
            "1000001", "1000001", "1000001", "1000001", "1000001", "1000001", "0000000", "1000001"),
    ];

    private static BuiltInRole Create(Guid id, string name, string description, params string[] matrix) =>
        WithSystem(id, name, description, system: "0000000", matrix);

    private static BuiltInRole WithSystem(Guid id, string name, string description, string system, params string[] matrix)
    {
        if (matrix.Length != MatrixModules.Length) throw new ArgumentException("matrix needs one entry per module");
        var actions = Enum.GetValues<PermissionAction>();
        var permissions = new List<(string, PermissionAction)>();
        for (var m = 0; m < MatrixModules.Length; m++)
        {
            if (matrix[m].Length != actions.Length) throw new ArgumentException($"bad matrix entry '{matrix[m]}'");
            for (var a = 0; a < actions.Length; a++)
            {
                if (matrix[m][a] == '1') permissions.Add((MatrixModules[m], actions[a]));
            }
        }
        // The UI matrix has no 系統 column: the administrator has all system actions and the
        // auditor may view (audit log); see docs/00-decisions.md.
        for (var a = 0; a < actions.Length; a++)
        {
            if (system[a] == '1') permissions.Add((Modules.System, actions[a]));
        }
        return new BuiltInRole(id, name, description, permissions);
    }
}
