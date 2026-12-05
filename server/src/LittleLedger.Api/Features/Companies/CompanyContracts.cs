using LittleLedger.Core.Domain;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Api.Features.Companies;

/// <summary>Fields the client may set when creating or updating a company.</summary>
public sealed record CompanyInput(
    string? Name,
    string? ShortName,
    string? TaxId,
    string? TaxRegNo,
    OrgType? OrgType,
    VatType? VatType,
    string? OwnerName,
    string? Phone,
    string? Address,
    short? FiscalStartMonth,
    string? StartPeriod,
    bool? EnforceSeparationOfDuties = null);

public sealed record CompanyDto(
    Guid Id,
    string Name,
    string ShortName,
    string? TaxId,
    string? TaxRegNo,
    OrgType OrgType,
    VatType VatType,
    string? OwnerName,
    string? Phone,
    string? Address,
    short FiscalStartMonth,
    string StartPeriod,
    Edition Edition,
    Guid? SandboxOf,
    bool EnforceSeparationOfDuties,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static CompanyDto From(Company c) => new(
        c.Id, c.Name, c.ShortName, c.TaxId, c.TaxRegNo, c.OrgType, c.VatType, c.OwnerName, c.Phone, c.Address,
        c.FiscalStartMonth, c.StartPeriod, c.Edition, c.SandboxOf, c.EnforceSeparationOfDuties, c.Version, c.CreatedAt, c.UpdatedAt);
}
