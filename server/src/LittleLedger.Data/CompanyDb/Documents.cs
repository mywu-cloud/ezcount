using LittleLedger.Core.Accounting;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Data.CompanyDb;

public enum DocumentType
{
    QuickEntry,
}

/// <summary>
/// documents (03-data-model.md). B3 only creates 簡易記帳 (quick_entry); the status mirrors the
/// generated journal entry (entry_id), which is the record in the ledger.
/// </summary>
public sealed class Document : Tracked
{
    public Guid Id { get; set; }
    public DocumentType DocType { get; set; }
    public string DocNo { get; set; } = "";
    public DateOnly DocDate { get; set; }
    public QuickEntryKind? QuickKind { get; set; }
    public string? CategoryCode { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    /// <summary>Transfers: the account the money goes to.</summary>
    public PaymentMethod? ToPaymentMethod { get; set; }
    /// <summary>Free text until the partners master exists (B4).</summary>
    public string? CounterpartyName { get; set; }
    public string? Note { get; set; }
    public string? InvoiceNo { get; set; }
    public EntryStatus Status { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public Guid? EntryId { get; set; }
    public bool CountsTowardTrial { get; set; }
}

/// <summary>
/// attachments (03-data-model.md). Kept inside the encrypted book instead of a loose file, so
/// receipts are encrypted and included in backups like the rest of the books.
/// </summary>
public sealed class Attachment
{
    public Guid Id { get; set; }
    public string Entity { get; set; } = "";
    public Guid EntityId { get; set; }
    public string FileName { get; set; } = "";
    public string Mime { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public byte[] Content { get; set; } = [];
    public Guid UploadedBy { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
}
