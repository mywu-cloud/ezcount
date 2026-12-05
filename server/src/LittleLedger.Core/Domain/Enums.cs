namespace LittleLedger.Core.Domain;

// Stored as snake_case text (see 03-data-model.md), e.g. VatType.General401 -> "general_401".

public enum OrgType
{
    Company,
    Firm,
    Professional,
    Individual,
}

public enum VatType
{
    General401,
    Mixed403,
    Small,
    Exempt,
}

public enum Edition
{
    Trial,
    Personal,
    Business,
    Pro,
}

public enum UserStatus
{
    Active,
    Disabled,
}

public enum LicenseModel
{
    Perpetual,
    Subscription,
}

/// <summary>Permission actions, in the column order used by the matrix in 05-ui-spec.md.</summary>
public enum PermissionAction
{
    View,
    Create,
    Update,
    Delete,
    Approve,
    Post,
    Export,
}
