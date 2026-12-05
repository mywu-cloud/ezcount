using LittleLedger.Core.Audit;

namespace LittleLedger.Core.Tests;

public class AuditChainVerifierTests
{
    private static List<StoredAuditEntry> Chain(int count, long firstId = 1)
    {
        var prev = AuditHash.Genesis;
        var list = new List<StoredAuditEntry>();
        for (var i = 0; i < count; i++)
        {
            var record = new AuditRecord(null, null, new DateTimeOffset(2026, 12, 5, 0, 0, i, TimeSpan.Zero), "PC", "create", "user", i.ToString(), null, $"{{\"n\":{i}}}");
            var hash = AuditHash.Compute(prev, record);
            list.Add(new StoredAuditEntry(firstId + i, record, prev, hash));
            prev = hash;
        }
        return list;
    }

    private static AuditVerification Verify(IEnumerable<StoredAuditEntry> rows)
    {
        var v = new AuditChainVerifier();
        foreach (var r in rows) if (!v.Add(r)) break;
        return v.Result;
    }

    [Fact]
    public void Intact_chain_is_valid()
    {
        var result = Verify(Chain(5));
        Assert.True(result.Valid);
        Assert.Equal(5, result.Checked);
        Assert.Equal(5, result.LastId);
        Assert.Null(result.BrokenAtId);
    }

    [Fact]
    public void Empty_log_is_valid() => Assert.True(Verify([]).Valid);

    [Fact]
    public void Edited_row_is_reported_by_id()
    {
        var rows = Chain(5);
        rows[2] = rows[2] with { Record = rows[2].Record with { After = "{\"n\":999}" } };
        var result = Verify(rows);
        Assert.False(result.Valid);
        Assert.Equal(3, result.BrokenAtId);
        Assert.Equal(AuditBreak.HashMismatch, result.Reason);
        Assert.Equal(2, result.Checked);
        Assert.Equal(2, result.LastId);
    }

    [Fact]
    public void Rehashed_edit_breaks_the_next_link()
    {
        var rows = Chain(5);
        var forged = rows[2].Record with { After = "{\"n\":999}" };
        rows[2] = rows[2] with { Record = forged, Hash = AuditHash.Compute(rows[2].PrevHash, forged) };
        var result = Verify(rows);
        Assert.Equal(4, result.BrokenAtId);
        Assert.Equal(AuditBreak.PrevHashMismatch, result.Reason);
    }

    [Fact]
    public void Deleted_row_is_reported()
    {
        var rows = Chain(5);
        rows.RemoveAt(1);
        var result = Verify(rows);
        Assert.Equal(3, result.BrokenAtId);
        Assert.Equal(AuditBreak.MissingEntries, result.Reason);
    }

    [Fact]
    public void Deleting_the_first_row_breaks_the_genesis_link()
    {
        var rows = Chain(3);
        rows.RemoveAt(0);
        var result = Verify(rows);
        Assert.Equal(2, result.BrokenAtId);
        Assert.Equal(AuditBreak.PrevHashMismatch, result.Reason);
    }

    [Fact]
    public void Rows_after_a_break_are_ignored()
    {
        var rows = Chain(3);
        rows[0] = rows[0] with { Hash = new string('f', 64) };
        var v = new AuditChainVerifier();
        Assert.False(v.Add(rows[0]));
        Assert.False(v.Add(rows[1]));
        Assert.Equal(1, v.Result.BrokenAtId);
    }
}
