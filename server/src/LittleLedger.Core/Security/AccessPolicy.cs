namespace LittleLedger.Core.Security;

/// <summary>Why an otherwise permitted action is refused.</summary>
public enum AccessDenial
{
    None,
    OutsideDepartmentScope,
    OutsideWarehouseScope,
    OverApprovalLimit,
    SelfApproval,
}

/// <summary>
/// Row-level rules that sit on top of module.action permissions (05-ui-spec.md 控管):
/// data scope (departments, warehouses), single-document approval limit and separation of
/// duties. Pure functions; endpoints that handle documents (B tasks) call them.
/// </summary>
public static class AccessPolicy
{
    /// <summary>null scope = every department / warehouse. A record with no department is visible to everyone in scope.</summary>
    public static bool InScope(IReadOnlyCollection<Guid>? scope, Guid? id) =>
        scope is null || id is null || scope.Contains(id.Value);

    public static AccessDenial CheckScope(
        IReadOnlyCollection<Guid>? deptScope, Guid? deptId,
        IReadOnlyCollection<Guid>? warehouseScope = null, Guid? warehouseId = null)
    {
        if (!InScope(deptScope, deptId)) return AccessDenial.OutsideDepartmentScope;
        if (!InScope(warehouseScope, warehouseId)) return AccessDenial.OutsideWarehouseScope;
        return AccessDenial.None;
    }

    /// <summary>
    /// Approval check: amount within the user's limit (null = unlimited) and, when separation
    /// of duties is enforced, the approver did not create the document.
    /// </summary>
    public static AccessDenial CheckApproval(
        decimal amount, decimal? approveLimit, Guid creatorId, Guid approverId, bool separationOfDuties)
    {
        if (separationOfDuties && creatorId == approverId) return AccessDenial.SelfApproval;
        if (approveLimit is { } limit && decimal.Abs(amount) > limit) return AccessDenial.OverApprovalLimit;
        return AccessDenial.None;
    }

    /// <summary>Chinese explanation with what to do next.</summary>
    public static string Explain(AccessDenial denial) => denial switch
    {
        AccessDenial.OutsideDepartmentScope => "這筆資料屬於您沒有存取權的部門。如需權限，請洽系統管理員調整資料範圍。",
        AccessDenial.OutsideWarehouseScope => "這筆資料屬於您沒有存取權的倉庫。如需權限，請洽系統管理員調整資料範圍。",
        AccessDenial.OverApprovalLimit => "金額超過您的單筆審核上限，請交由上限較高的主管審核。",
        AccessDenial.SelfApproval => "依職能分離規定，不能審核自己建立的單據，請交由其他人審核。",
        _ => "",
    };
}
