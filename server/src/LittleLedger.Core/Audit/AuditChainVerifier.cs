namespace LittleLedger.Core.Audit;

/// <summary>One stored row as read back from audit_log.</summary>
public sealed record StoredAuditEntry(long Id, AuditRecord Record, string PrevHash, string Hash);

public enum AuditBreak
{
    /// <summary>The row's content no longer produces its stored hash (row edited).</summary>
    HashMismatch,

    /// <summary>The row does not point at the previous row's hash (row deleted, inserted or reordered).</summary>
    PrevHashMismatch,

    /// <summary>Ids are not consecutive (row deleted).</summary>
    MissingEntries,
}

public sealed record AuditVerification(bool Valid, long Checked, long? BrokenAtId, AuditBreak? Reason, long? LastId)
{
    public static AuditVerification Ok(long checkedCount, long? lastId) => new(true, checkedCount, null, null, lastId);
}

/// <summary>
/// Walks the chain in id order and stops at the first break, so the reported id is where
/// tampering begins (everything after it is unverifiable). Feed it rows batch by batch.
/// </summary>
public sealed class AuditChainVerifier
{
    private string _expectedPrev = AuditHash.Genesis;
    private long? _lastId;
    private long _checked;

    public AuditVerification? Failure { get; private set; }

    /// <summary>Returns false once a break was found; further rows are ignored.</summary>
    public bool Add(StoredAuditEntry entry)
    {
        if (Failure is not null) return false;

        if (_lastId is { } last && entry.Id != last + 1)
            return Fail(entry.Id, AuditBreak.MissingEntries);
        if (entry.PrevHash != _expectedPrev)
            return Fail(entry.Id, AuditBreak.PrevHashMismatch);
        if (AuditHash.Compute(entry.PrevHash, entry.Record) != entry.Hash)
            return Fail(entry.Id, AuditBreak.HashMismatch);

        _expectedPrev = entry.Hash;
        _lastId = entry.Id;
        _checked++;
        return true;
    }

    public AuditVerification Result => Failure ?? AuditVerification.Ok(_checked, _lastId);

    private bool Fail(long id, AuditBreak reason)
    {
        Failure = new AuditVerification(false, _checked, id, reason, _lastId);
        return false;
    }
}
