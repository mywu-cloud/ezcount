using LittleLedger.Core.Domain;
using LittleLedger.Core.Security;
using static LittleLedger.Core.Domain.PermissionAction;

namespace LittleLedger.Core.Tests;

public class BuiltInRolesTests
{
    private static BuiltInRole Role(Guid id) => BuiltInRoles.All.Single(r => r.Id == id);

    private static HashSet<PermissionAction> Actions(Guid roleId, string module) =>
        Role(roleId).Permissions.Where(p => p.Module == module).Select(p => p.Action).ToHashSet();

    [Fact]
    public void There_are_seven_roles_with_unique_ids_and_names()
    {
        Assert.Equal(7, BuiltInRoles.All.Count);
        Assert.Equal(7, BuiltInRoles.All.Select(r => r.Id).Distinct().Count());
        Assert.Equal(
            ["系統管理員", "會計主管", "會計人員", "業務／門市", "採購／倉管", "人資", "查帳者（唯讀）"],
            BuiltInRoles.All.Select(r => r.Name));
    }

    [Fact]
    public void Administrator_has_every_permission_including_system()
    {
        var admin = Role(BuiltInRoles.AdministratorId);
        Assert.Equal(Modules.All.Count * 7, admin.Permissions.Count);
        Assert.Equal(Enum.GetValues<PermissionAction>().ToHashSet(), Actions(BuiltInRoles.AdministratorId, Modules.System));
    }

    [Fact]
    public void Only_the_administrator_manages_the_system_and_the_auditor_may_view_it()
    {
        Assert.Equal([View], Actions(BuiltInRoles.AuditorId, Modules.System));
        foreach (var role in BuiltInRoles.All.Where(r => r.Id != BuiltInRoles.AdministratorId && r.Id != BuiltInRoles.AuditorId))
            Assert.DoesNotContain(role.Permissions, p => p.Module == Modules.System);
    }

    [Fact]
    public void Matrix_matches_the_ui_spec()
    {
        // Spot checks against 05-ui-spec.md「預設角色與權限矩陣」.
        Assert.Equal([View, Create, Update, Export], Actions(BuiltInRoles.AccountantId, Modules.GeneralLedger));
        Assert.Equal([View, Create, Update], Actions(BuiltInRoles.AccountantId, Modules.Cashbook));
        Assert.Empty(Actions(BuiltInRoles.AccountantId, Modules.Payroll));
        Assert.Equal([View, Approve, Post, Export], Actions(BuiltInRoles.ChiefAccountantId, Modules.Sales));
        Assert.Equal([View, Approve, Export], Actions(BuiltInRoles.ChiefAccountantId, Modules.EInvoice));
        Assert.Equal([View, Create], Actions(BuiltInRoles.SalesId, Modules.EInvoice));
        Assert.Equal([View, Create, Update, Delete], Actions(BuiltInRoles.PurchasingId, Modules.Inventory));
        Assert.Equal([View, Create, Update, Delete, Export], Actions(BuiltInRoles.HumanResourcesId, Modules.Payroll));
        Assert.Empty(Actions(BuiltInRoles.AuditorId, Modules.Payroll));
        foreach (var module in Modules.All.Where(m => m is not Modules.Payroll and not Modules.System))
            Assert.Equal([View, Export], Actions(BuiltInRoles.AuditorId, module));
    }
}
