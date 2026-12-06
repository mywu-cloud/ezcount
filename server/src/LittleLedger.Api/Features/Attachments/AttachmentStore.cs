using LittleLedger.Api.Infrastructure;
using LittleLedger.Core.Attachments;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.SystemDb;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Attachments;

public sealed record AttachmentDto(Guid Id, string FileName, string Mime, long Size, DateTimeOffset UploadedAt);

/// <summary>A checked upload: name, type from the file's signature, bytes and hash.</summary>
public sealed record Upload(string FileName, string Mime, byte[] Content, string Sha256);

/// <summary>
/// 附件 (B10), shared by every record that takes attachments (簡易記帳、收款單、傳票). Each endpoint keeps its
/// own route and permission (附件的權限依所屬單據) and calls these helpers inside its book transaction.
/// Files are stored once per book by SHA-256; the same file on the same record is not linked twice.
/// </summary>
public static class AttachmentStore
{
    /// <summary>Entity names in <c>attachments.entity</c>.</summary>
    public const string DocumentEntity = "document";
    public const string JournalEntryEntity = "journal_entry";

    /// <summary>Reads the multipart field <c>file</c>. Call it after the permission filter (not via IFormFile binding).</summary>
    public static async Task<Upload> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        var file = request.HasFormContentType ? (await request.ReadFormAsync(ct)).Files["file"] : null;
        if (file is null || file.Length == 0)
            throw new ApiException(StatusCodes.Status400BadRequest, "FILE_REQUIRED", "沒有收到檔案", "請選擇收據照片或 PDF 檔後再上傳。");
        if (file.Length > AttachmentRules.MaxBytes)
            throw new ApiException(StatusCodes.Status413PayloadTooLarge, "FILE_TOO_LARGE", "檔案太大",
                $"每個附件最大 10 MB，這個檔案有 {file.Length / 1024 / 1024.0:0.#} MB。請縮小照片後再上傳。");
        byte[] content;
        using (var ms = new MemoryStream())
        {
            await file.CopyToAsync(ms, ct);
            content = ms.ToArray();
        }
        var mime = AttachmentRules.Sniff(content)
            ?? throw new ApiException(StatusCodes.Status415UnsupportedMediaType, "FILE_TYPE_NOT_ALLOWED", "不支援的檔案格式",
                "附件只接受 JPEG、PNG、WebP、HEIC 圖片或 PDF 檔。如果是其他格式，請先轉成 PDF 或拍照後再上傳。");
        return new Upload(AttachmentRules.CleanFileName(file.FileName, mime), mime, content, AttachmentRules.Sha256Hex(content));
    }

    /// <summary>
    /// Links <paramref name="upload"/> to a record. Returns the new link, or the existing one when the same
    /// file is already on this record (<c>Created = false</c>). Run inside the book write transaction.
    /// </summary>
    public static async Task<(AttachmentDto Dto, bool Created)> AddAsync(
        CompanyDbContext book, string entity, Guid entityId, Upload upload, Guid userId, DateTimeOffset now, AuditWriter audit, Guid companyId,
        CancellationToken ct)
    {
        var existing = await book.Attachments.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Entity == entity && a.EntityId == entityId && a.Sha256 == upload.Sha256, ct);
        if (existing is not null) return (Dto(existing), false);
        if (await book.Attachments.CountAsync(a => a.Entity == entity && a.EntityId == entityId, ct) >= AttachmentRules.MaxPerRecord)
            throw new ApiException(StatusCodes.Status409Conflict, "TOO_MANY_ATTACHMENTS", "附件數量已達上限",
                $"每筆記錄最多 {AttachmentRules.MaxPerRecord} 個附件。");

        var stored = await book.AttachmentBlobs.AnyAsync(b => b.Sha256 == upload.Sha256, ct);
        if (!stored)
            book.AttachmentBlobs.Add(new AttachmentBlob { Sha256 = upload.Sha256, Content = upload.Content, Size = upload.Content.LongLength, CreatedAt = now });
        var a = new Attachment
        {
            Id = Guid.CreateVersion7(), Entity = entity, EntityId = entityId, FileName = upload.FileName, Mime = upload.Mime,
            Size = upload.Content.LongLength, Sha256 = upload.Sha256, UploadedBy = userId, UploadedAt = now,
        };
        book.Attachments.Add(a);
        await book.SaveChangesAsync(ct);
        await audit.AppendAsync("create", "attachment", a.Id.ToString(), null,
            new { a.Entity, a.EntityId, a.FileName, a.Mime, a.Size, a.Sha256, reusedStoredFile = stored }, companyId: companyId, userId: userId, ct: ct);
        return (Dto(a), true);
    }

    public static async Task<IReadOnlyList<AttachmentDto>> ListAsync(CompanyDbContext book, string entity, Guid entityId, CancellationToken ct) =>
        (await book.Attachments.AsNoTracking().Where(a => a.Entity == entity && a.EntityId == entityId).ToListAsync(ct))
        .OrderBy(a => a.UploadedAt).Select(Dto).ToList();

    /// <summary>The file; <paramref name="inline"/> lets the app preview it instead of saving it.</summary>
    public static async Task<IResult> DownloadAsync(CompanyDbContext book, string entity, Guid entityId, Guid attachmentId, bool inline, CancellationToken ct)
    {
        var a = await book.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId && x.Entity == entity && x.EntityId == entityId, ct)
            ?? throw ApiErrors.NotFound("附件");
        var content = await book.AttachmentBlobs.AsNoTracking().Where(b => b.Sha256 == a.Sha256).Select(b => b.Content).FirstAsync(ct);
        return inline
            ? Results.File(content, a.Mime) // no file name: Content-Disposition stays off, so the browser shows it
            : Results.File(content, a.Mime, a.FileName);
    }

    /// <summary>Removes a record's links (when a draft is deleted) and any stored file no other record uses.</summary>
    public static async Task RemoveAllAsync(CompanyDbContext book, string entity, Guid entityId, CancellationToken ct)
    {
        var links = await book.Attachments.Where(a => a.Entity == entity && a.EntityId == entityId).ToListAsync(ct);
        if (links.Count == 0) return;
        book.Attachments.RemoveRange(links);
        await book.SaveChangesAsync(ct);
        var hashes = links.Select(l => l.Sha256).Distinct().ToList();
        var stillUsed = await book.Attachments.Where(a => hashes.Contains(a.Sha256)).Select(a => a.Sha256).Distinct().ToListAsync(ct);
        var orphans = hashes.Except(stillUsed).ToList();
        if (orphans.Count == 0) return;
        await book.AttachmentBlobs.Where(b => orphans.Contains(b.Sha256)).ExecuteDeleteAsync(ct);
    }

    private static AttachmentDto Dto(Attachment a) => new(a.Id, a.FileName, a.Mime, a.Size, a.UploadedAt);
}
