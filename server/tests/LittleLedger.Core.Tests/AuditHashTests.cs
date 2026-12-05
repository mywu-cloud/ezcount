using LittleLedger.Core.Audit;

namespace LittleLedger.Core.Tests;

public class AuditHashTests
{
    private static readonly AuditRecord Sample = new(
        Guid.Parse("0193a000-0000-7000-8000-0000000000aa"), null,
        new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero),
        "PC-01", "create", "company", "abc", null, "{\"name\":\"小帳房\"}");

    [Fact]
    public void Is_deterministic_hex_sha256()
    {
        var a = AuditHash.Compute(AuditHash.Genesis, Sample);
        Assert.Equal(a, AuditHash.Compute(AuditHash.Genesis, Sample));
        Assert.Matches("^[0-9a-f]{64}$", a);
    }

    [Fact]
    public void Same_instant_in_another_offset_hashes_the_same()
    {
        var shifted = Sample with { At = Sample.At.ToOffset(TimeSpan.FromHours(8)) };
        Assert.Equal(AuditHash.Compute(AuditHash.Genesis, Sample), AuditHash.Compute(AuditHash.Genesis, shifted));
    }

    [Fact]
    public void Any_change_alters_the_hash()
    {
        var baseline = AuditHash.Compute(AuditHash.Genesis, Sample);
        AuditRecord[] variants =
        [
            Sample with { CompanyId = null },
            Sample with { UserId = Guid.Empty },
            Sample with { At = Sample.At.AddTicks(1) },
            Sample with { Device = "PC-02" },
            Sample with { Action = "update" },
            Sample with { Entity = "user" },
            Sample with { EntityId = null },
            Sample with { EntityId = "" },
            Sample with { Before = "{}" },
            Sample with { After = "{\"name\":\"小帳戶\"}" },
        ];
        foreach (var v in variants) Assert.NotEqual(baseline, AuditHash.Compute(AuditHash.Genesis, v));
        Assert.NotEqual(baseline, AuditHash.Compute(new string('1', 64), Sample));
    }
}
