using LittleLedger.Core.Accounting;
using LittleLedger.Data.SystemDb;

namespace LittleLedger.Data.CompanyDb;

public enum DocumentType
{
    QuickEntry,
    Receipt,
    /// <summary>付款並扣繳 (B6): a payment to an individual with income tax and NHI withheld.</summary>
    Payment,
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

    /// <summary>The bank account money moved through (B5); null = the generic 銀行存款 account.</summary>
    public Guid? BankAccountId { get; set; }
    /// <summary>收款單: the customer.</summary>
    public Guid? PartnerId { get; set; }
    public Guid? SubmittedBy { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? PostedBy { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public string? VoidReason { get; set; }
    /// <summary>單據編輯鎖 (02-architecture.md): released after 15 idle minutes.</summary>
    public Guid? LockUserId { get; set; }
    public DateTimeOffset? LockExpiresAt { get; set; }

    public List<DocumentAllocation> Allocations { get; set; } = [];
}

/// <summary>收款單沖帳: the part of an open receivable (a journal line) this receipt settles.</summary>
public sealed class DocumentAllocation
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public short LineNo { get; set; }
    public Guid JournalLineId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>partners 往來對象 (03-data-model.md).</summary>
public sealed class Partner : Tracked
{
    public Guid Id { get; set; }
    public PartnerKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string? TaxId { get; set; }
    public string? Contact { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public int PaymentTermsDays { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// attachments (03-data-model.md). Kept inside the encrypted book instead of a loose file, so
/// receipts are encrypted and included in backups like the rest of the books.
/// </summary>
/// <summary>An attachment link: which record uses which stored file (B10: the bytes live once in <see cref="AttachmentBlob"/>).</summary>
public sealed class Attachment
{
    public Guid Id { get; set; }
    public string Entity { get; set; } = "";
    public Guid EntityId { get; set; }
    public string FileName { get; set; } = "";
    public string Mime { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public Guid UploadedBy { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
}

/// <summary>A stored file, one per distinct content (SHA-256) in the company book (B10 去重).</summary>
public sealed class AttachmentBlob
{
    public string Sha256 { get; set; } = "";
    public byte[] Content { get; set; } = [];
    public long Size { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// withholdings 扣繳紀錄 (03-data-model.md), one per payment document. The payee's ID number is
/// field-encrypted; a masked copy is kept for lists.
/// </summary>
public sealed class Withholding
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public LittleLedger.Core.Withholding.IncomeType IncomeType { get; set; }
    public string PayeeName { get; set; } = "";
    public string PayeeIdEnc { get; set; } = "";
    public string PayeeIdMasked { get; set; } = "";
    public string PayeeAddress { get; set; } = "";
    public DateOnly PayDate { get; set; }
    /// <summary>所得所屬期間, YYYY-MM.</summary>
    public string PeriodFrom { get; set; } = "";
    public string PeriodTo { get; set; } = "";
    public decimal GrossAmount { get; set; }
    public decimal WithholdingTax { get; set; }
    public decimal NhiSupplement { get; set; }
    public bool NhiExempt { get; set; }
    /// <summary>9A 業別、51 房屋稅籍編號 etc. (media-file field 11), free text until the media file is built.</summary>
    public string? DetailCode { get; set; }
}
