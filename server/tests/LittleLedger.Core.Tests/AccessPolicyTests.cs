using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;

namespace LittleLedger.Core.Tests;

public class AccessPolicyTests
{
    private static readonly Guid DeptA = Guid.NewGuid();
    private static readonly Guid DeptB = Guid.NewGuid();
    private static readonly Guid Amy = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    [Fact]
    public void Null_scope_means_everything()
    {
        Assert.Equal(AccessDenial.None, AccessPolicy.CheckScope(null, DeptA));
        Assert.True(AccessPolicy.InScope(null, DeptB));
    }

    [Fact]
    public void Scope_limits_departments_and_warehouses()
    {
        Guid[] onlyA = [DeptA];
        Assert.Equal(AccessDenial.None, AccessPolicy.CheckScope(onlyA, DeptA));
        Assert.Equal(AccessDenial.OutsideDepartmentScope, AccessPolicy.CheckScope(onlyA, DeptB));
        Assert.Equal(AccessDenial.None, AccessPolicy.CheckScope(onlyA, null)); // record without a department
        Assert.Equal(AccessDenial.OutsideWarehouseScope, AccessPolicy.CheckScope(null, DeptA, onlyA, DeptB));
        Assert.Equal(AccessDenial.OutsideDepartmentScope, AccessPolicy.CheckScope([], DeptA));
    }

    [Fact]
    public void Approval_limit_applies_to_absolute_amount()
    {
        Assert.Equal(AccessDenial.None, AccessPolicy.CheckApproval(50_000m, 50_000m, Amy, Bob, true));
        Assert.Equal(AccessDenial.OverApprovalLimit, AccessPolicy.CheckApproval(50_000.01m, 50_000m, Amy, Bob, true));
        Assert.Equal(AccessDenial.OverApprovalLimit, AccessPolicy.CheckApproval(-60_000m, 50_000m, Amy, Bob, true));
        Assert.Equal(AccessDenial.None, AccessPolicy.CheckApproval(9_999_999m, null, Amy, Bob, true));
    }

    [Fact]
    public void Separation_of_duties_can_be_turned_off()
    {
        Assert.Equal(AccessDenial.SelfApproval, AccessPolicy.CheckApproval(100m, null, Amy, Amy, separationOfDuties: true));
        Assert.Equal(AccessDenial.None, AccessPolicy.CheckApproval(100m, null, Amy, Amy, separationOfDuties: false));
    }

    [Fact]
    public void Every_denial_is_explained_in_chinese()
    {
        foreach (var d in Enum.GetValues<AccessDenial>().Where(d => d != AccessDenial.None))
            Assert.Contains("。", AccessPolicy.Explain(d));
        Assert.Equal("", AccessPolicy.Explain(AccessDenial.None));
    }

    [Fact]
    public void Module_and_action_names()
    {
        Assert.Equal("系統管理", Modules.DisplayName(Modules.System));
        Assert.Equal("總帳傳票", Modules.DisplayName(Modules.GeneralLedger));
        Assert.Equal("過帳", Modules.DisplayName(PermissionAction.Post));
        Assert.True(Modules.IsKnown("payroll"));
        Assert.False(Modules.IsKnown("hr"));
        foreach (var m in Modules.All) Assert.NotEqual(m, Modules.DisplayName(m));
        foreach (var a in Enum.GetValues<PermissionAction>()) Assert.NotEqual(a.ToString(), Modules.DisplayName(a));
    }
}
