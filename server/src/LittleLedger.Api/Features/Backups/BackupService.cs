using System.Security.Cryptography;
using LittleLedger.Api.Features.Companies;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Core;
using LittleLedger.Core.Backup;
using LittleLedger.Core.Domain;
using LittleLedger.Core.Licensing;
using LittleLedger.Core.Security;
using LittleLedger.Core.Serialization;
using LittleLedger.Core.Trial;
using LittleLedger.Data;
using LittleLedger.Data.Backup;
using LittleLedger.Data.CompanyDb;
using LittleLedger.Data.Security;
using LittleLedger.Data.SystemDb;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LittleLedger.Api.Features.Backups;

/// <summary>
/// Backups of one company's book: create (manual, scheduled, pre-restore), retention,
/// restore into a read-only sandbox company, and restore over the real book.
/// </summary>
public sealed class BackupService(
    SystemDbContext db, CompanyBooks books, IKeyStore keys, StorageOptions storage, AuditWriter audit, TimeProvider clock,
    ILogger<BackupService> logger)
{
    public static string KeyName(Guid companyId, string keyId) => $"backup-{companyId:N}-{keyId}";

    // ---------- password ----------

    public async Task SetPasswordAsync(Guid cid, string password, CancellationToken ct)
    {
        var key = BackupKey.FromPassword(password);
        keys.Set(KeyName(cid, key.KeyId), key.ToStored()); // old keys stay: older backups remain restorable
        var company = await db.Companies.FirstAsync(c => c.Id == cid, ct);
        company.BackupKeyId = key.KeyId;
    }

    private BackupKey KeyFor(Guid cid, string keyId) =>
        BackupKey.FromStored(keys.Get(KeyName(cid, keyId)) ?? throw new ApiException(StatusCodes.Status409Conflict,
            "BACKUP_KEY_MISSING", "找不到備份金鑰", "這份備份的加密金鑰不在這台電腦上，無法在此還原。"));

    // ---------- create ----------

    public async Task<BackupRecord> CreateAsync(Guid cid, BackupKind kind, Guid? userId, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        if (company.SandboxOf is not null) throw CompanyGuard.SandboxReadOnly();
        if (company.BackupKeyId is null)
            throw new ApiException(StatusCodes.Status409Conflict, "BACKUP_PASSWORD_NOT_SET", "尚未設定備份密碼",
                "備份檔會用備份密碼加密。請先到「系統管理 > 備份」設定備份密碼，並妥善保管：忘記密碼就無法在其他電腦還原。");
        var key = KeyFor(cid, company.BackupKeyId);

        // Make sure the book exists and is migrated before copying it.
        await (await books.OpenAsync(cid, company.DbLocation, ct)).DisposeAsync();

        var now = clock.GetUtcNow();
        var id = Guid.CreateVersion7();
        var dir = storage.BackupDirectory(cid);
        Directory.CreateDirectory(dir);
        var local = TimeZoneInfo.ConvertTime(now, BackupPolicy.Taipei);
        var fileName = $"{local:yyyyMMdd-HHmmss}-{SnakeCase.Of(kind)}-{id.ToString("N")[^8..]}.llbak"; // random part of the v7 id
        var archive = Path.Combine(dir, fileName);

        using var temp = new TempFolder(storage);
        var plain = temp.File("book.db");
        BookFiles.Export(Path.GetFullPath(company.DbLocation), books.GetKey(cid), plain, null);
        var schema = SchemaVersionOf(plain);
        WriteProfile(plain, company);
        BackupArchive.Write(plain, archive, key, cid, now, kind, ProductInfo.Version, schema);

        var record = new BackupRecord
        {
            Id = id,
            CompanyId = cid,
            CreatedAt = now,
            CreatedBy = userId,
            Kind = kind,
            FileName = fileName,
            SizeBytes = new FileInfo(archive).Length,
            Sha256 = await HashAsync(archive, ct),
            KeyId = key.KeyId,
            SchemaVersion = schema,
            AppVersion = ProductInfo.Version,
        };
        try
        {
            await db.InWriteTransactionAsync(async () =>
            {
                db.Backups.Add(record);
                await db.SaveChangesAsync(ct);
                await audit.AppendAsync("backup", "backup", id.ToString(), null,
                    new { kind = SnakeCase.Of(kind), record.FileName, record.SizeBytes, record.Sha256 }, companyId: cid, userId: userId, ct: ct);
                return 0;
            }, ct);
        }
        catch
        {
            File.Delete(archive);
            throw;
        }

        if (kind == BackupKind.Scheduled) await ApplyRetentionAsync(cid, ct);
        return record;
    }

    private async Task ApplyRetentionAsync(Guid cid, CancellationToken ct)
    {
        var all = await db.Backups.Where(b => b.CompanyId == cid).ToListAsync(ct);
        var doomed = BackupPolicy.SelectForDeletion(all.Select(b => new BackupInfo(b.Id, b.CreatedAt, b.Kind)), clock.GetUtcNow()).ToHashSet();
        if (doomed.Count == 0) return;
        var records = all.Where(b => doomed.Contains(b.Id)).ToList();
        await db.InWriteTransactionAsync(async () =>
        {
            db.Backups.RemoveRange(records);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("delete", "backup", null, new { files = records.Select(r => r.FileName) }, new { reason = "retention" },
                companyId: cid, ct: ct);
            return 0;
        }, ct);
        foreach (var r in records)
        {
            var path = Path.Combine(storage.BackupDirectory(cid), r.FileName);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ---------- restore ----------

    /// <summary>
    /// Restores a backup into a read-only sandbox company (replacing an earlier sandbox of the
    /// same company), so the data can be checked without touching the real book.
    /// </summary>
    public async Task<Company> RestoreToSandboxAsync(Guid cid, Guid backupId, Guid userId, CancellationToken ct)
    {
        var (company, record) = await LoadAsync(cid, backupId, ct);
        using var temp = new TempFolder(storage);
        var plain = ExtractChecked(cid, record, temp);

        var sandboxId = Guid.CreateVersion7();
        var sandboxPath = storage.CompanyBookPath(sandboxId);
        Directory.CreateDirectory(Path.GetDirectoryName(sandboxPath)!);
        BookFiles.Export(plain, null, sandboxPath, books.GetOrCreateKey(sandboxId));

        var restoredAt = TimeZoneInfo.ConvertTime(record.CreatedAt, BackupPolicy.Taipei);
        var label = $"（沙盒 {restoredAt.Year - 1911}/{restoredAt:MM/dd HH:mm}）";
        var now = clock.GetUtcNow();
        var sandbox = new Company
        {
            Id = sandboxId,
            Name = company.Name.Length + label.Length > 100 ? company.Name[..(100 - label.Length)] + label : company.Name + label,
            ShortName = "沙盒",
            TaxId = company.TaxId,
            TaxRegNo = company.TaxRegNo,
            OrgType = company.OrgType,
            VatType = company.VatType,
            OwnerName = company.OwnerName,
            Phone = company.Phone,
            Address = company.Address,
            FiscalStartMonth = company.FiscalStartMonth,
            StartPeriod = company.StartPeriod,
            Edition = company.Edition,
            DbLocation = sandboxPath,
            SandboxOf = cid,
            BackupScheduleEnabled = false,
            EnforceSeparationOfDuties = company.EnforceSeparationOfDuties,
            CreatedAt = now,
            CreatedBy = userId,
            UpdatedAt = now,
            UpdatedBy = userId,
        };

        List<Company> previous = [];
        try
        {
            await db.InWriteTransactionAsync(async () =>
            {
                previous = await db.Companies.Where(c => c.SandboxOf == cid).ToListAsync(ct);
                var previousIds = previous.Select(p => p.Id).ToList();
                db.UserCompanyRoles.RemoveRange(await db.UserCompanyRoles.Where(r => previousIds.Contains(r.CompanyId)).ToListAsync(ct));
                db.Companies.RemoveRange(previous);

                db.Companies.Add(sandbox);
                // Same people, same roles as the real company.
                var roles = await db.UserCompanyRoles.AsNoTracking().Where(r => r.CompanyId == cid).ToListAsync(ct);
                db.UserCompanyRoles.AddRange(roles.Select(r => new UserCompanyRole
                {
                    UserId = r.UserId, CompanyId = sandboxId, RoleId = r.RoleId, DeptScope = r.DeptScope, WarehouseScope = r.WarehouseScope,
                    ApproveLimit = r.ApproveLimit, CanViewSensitive = r.CanViewSensitive, CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId,
                }));
                await db.SaveChangesAsync(ct);
                await audit.AppendAsync("restore_sandbox", "backup", backupId.ToString(), null,
                    new { sandboxCompanyId = sandboxId, record.FileName }, companyId: cid, userId: userId, ct: ct);
                return 0;
            }, ct);
        }
        catch
        {
            books.DeleteBook(sandboxId, sandboxPath);
            throw;
        }

        foreach (var old in previous)
        {
            try { books.DeleteBook(old.Id, old.DbLocation); }
            catch (IOException e) { logger.LogWarning(e, "Could not delete old sandbox book {Path}", old.DbLocation); }
        }
        return sandbox;
    }

    /// <summary>
    /// Replaces the real book with the backup. A pre-restore backup of the current book is
    /// taken first, so the restore itself can be undone.
    /// </summary>
    public async Task<BackupRecord> RestoreAsync(Guid cid, Guid backupId, Guid userId, CancellationToken ct)
    {
        var (company, record) = await LoadAsync(cid, backupId, ct);
        using var temp = new TempFolder(storage);
        var plain = ExtractChecked(cid, record, temp);

        var safety = await CreateAsync(cid, BackupKind.PreRestore, userId, ct);

        var bookPath = Path.GetFullPath(company.DbLocation);
        var staged = bookPath + ".restoring";
        BookFiles.Export(plain, null, staged, books.GetKey(cid));
        await db.InWriteTransactionAsync(async () =>
        {
            await audit.AppendAsync("restore", "backup", backupId.ToString(), null,
                new { record.FileName, preRestoreBackupId = safety.Id }, companyId: cid, userId: userId, ct: ct);
            books.Invalidate(bookPath);
            BookFiles.Replace(staged, bookPath);
            return 0;
        }, ct);
        return safety;
    }

    private async Task<(Company Company, BackupRecord Record)> LoadAsync(Guid cid, Guid backupId, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        if (company.SandboxOf is not null) throw CompanyGuard.SandboxReadOnly();
        var record = await db.Backups.AsNoTracking().FirstOrDefaultAsync(b => b.Id == backupId && b.CompanyId == cid, ct)
                     ?? throw ApiErrors.NotFound("備份");
        return (company, record);
    }

    /// <summary>Verifies the file hash, decrypts it and refuses books from a newer program version.</summary>
    private string ExtractChecked(Guid cid, BackupRecord record, TempFolder temp)
    {
        var archive = Path.Combine(storage.BackupDirectory(cid), record.FileName);
        if (!File.Exists(archive))
            throw new ApiException(StatusCodes.Status409Conflict, "BACKUP_FILE_MISSING", "找不到備份檔",
                $"備份檔 {record.FileName} 已不在備份資料夾中，可能被移動或刪除。請放回原位後再試。");
        if (HashAsync(archive, CancellationToken.None).GetAwaiter().GetResult() != record.Sha256)
            throw BackupCorrupt();

        var plain = temp.File("restore.db");
        try
        {
            BackupArchive.Extract(archive, KeyFor(cid, record.KeyId), plain);
        }
        catch (BackupFormatException)
        {
            throw BackupCorrupt();
        }
        EnsureKnownSchema(plain);
        ReadAndStripProfile(plain);
        return plain;
    }

    private static void EnsureKnownSchema(string plain)
    {
        var schema = SchemaVersionOf(plain);
        if (schema.Length > 0 && !CompanyBooks.KnownMigrations.Contains(schema))
            throw new ApiException(StatusCodes.Status409Conflict, "BACKUP_TOO_NEW", "備份來自較新版本",
                "這份備份由較新版的小帳房建立，請先更新程式再還原。");
    }

    // ---------- import (.llbak from another computer) ----------

    /// <summary>The longest PBKDF2 run a header may ask for, so a crafted file cannot tie up the server.</summary>
    private const int MaxIterations = 10_000_000;

    private sealed record CheckedUpload(BackupHeader Header, BackupKey Key, string Archive, string Plain, CompanyInput? Profile);

    /// <summary>Reads the header, derives the key from the password and decrypts once to prove both are right.</summary>
    private static CheckedUpload CheckUpload(Stream upload, string? password, TempFolder temp)
    {
        if (string.IsNullOrEmpty(password))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["password"] = ["請輸入建立這份備份時的備份密碼。"] });
        var archive = temp.File("upload.llbak");
        using (var f = File.Create(archive)) upload.CopyTo(f);

        BackupHeader header;
        try
        {
            header = BackupArchive.ReadHeader(archive);
        }
        catch (Exception e) when (e is BackupFormatException or EndOfStreamException or System.Text.Json.JsonException or FormatException)
        {
            throw NotABackup();
        }
        if (header.Kdf != "pbkdf2-sha256" || header.Iterations is < 1 or > MaxIterations) throw NotABackup();

        BackupKey key;
        try
        {
            key = BackupKey.FromPassword(password, Convert.FromBase64String(header.Salt), header.Iterations);
        }
        catch (FormatException)
        {
            throw NotABackup();
        }
        var plain = temp.File("import.db");
        try
        {
            BackupArchive.Extract(archive, key, plain);
        }
        catch (BackupFormatException)
        {
            throw new ValidationFailedException(new Dictionary<string, string[]>
            {
                ["password"] = ["備份密碼不正確，或備份檔已損壞。請確認是建立這份備份時設定的備份密碼。"],
            });
        }
        EnsureKnownSchema(plain);
        var profile = ReadAndStripProfile(plain);
        return new CheckedUpload(header, key, archive, plain, profile);
    }

    private static ApiException NotABackup() =>
        new(StatusCodes.Status422UnprocessableEntity, "BACKUP_INVALID", "不是小帳房備份檔",
            "請選擇小帳房建立的備份檔（副檔名 .llbak），例如在原電腦「備份與還原」下載的檔案。");

    /// <summary>Copies a checked upload into the company's backup folder and lists it as an imported backup.</summary>
    private async Task<BackupRecord> RegisterImportAsync(Guid cid, CheckedUpload upload, Guid? userId, bool inTransaction, CancellationToken ct)
    {
        var dir = storage.BackupDirectory(cid);
        Directory.CreateDirectory(dir);
        var id = Guid.CreateVersion7();
        var local = TimeZoneInfo.ConvertTime(upload.Header.CreatedAt, BackupPolicy.Taipei);
        var fileName = $"{local:yyyyMMdd-HHmmss}-imported-{id.ToString("N")[^8..]}.llbak";
        var path = Path.Combine(dir, fileName);
        File.Copy(upload.Archive, path);
        keys.Set(KeyName(cid, upload.Key.KeyId), upload.Key.ToStored());

        var record = new BackupRecord
        {
            Id = id,
            CompanyId = cid,
            CreatedAt = upload.Header.CreatedAt,
            CreatedBy = userId,
            Kind = BackupKind.Imported,
            FileName = fileName,
            SizeBytes = new FileInfo(path).Length,
            Sha256 = await HashAsync(path, ct),
            KeyId = upload.Key.KeyId,
            SchemaVersion = upload.Header.SchemaVersion,
            AppVersion = upload.Header.AppVersion,
        };
        async Task<int> Write()
        {
            db.Backups.Add(record);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync("import", "backup", id.ToString(), null,
                new { record.FileName, record.SizeBytes, record.Sha256, backupCreatedAt = upload.Header.CreatedAt, sourceCompany = upload.Profile?.Name },
                companyId: cid, userId: userId, ct: ct);
            return 0;
        }
        try
        {
            if (inTransaction) await Write();
            else await db.InWriteTransactionAsync(Write, ct);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        return record;
    }

    /// <summary>
    /// Adds a .llbak to this company's backup list (kind imported) after checking its password. From
    /// there it can be restored to a sandbox or over the books like any other backup.
    /// </summary>
    public async Task<(BackupRecord Record, string? SourceCompany)> ImportAsync(Guid cid, Stream upload, string? password, Guid? userId, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw ApiErrors.NotFound("公司");
        if (company.SandboxOf is not null) throw CompanyGuard.SandboxReadOnly();
        using var temp = new TempFolder(storage);
        var checkedUpload = CheckUpload(upload, password, temp);
        var record = await RegisterImportAsync(cid, checkedUpload, userId, inTransaction: false, ct);
        return (record, checkedUpload.Profile?.Name);
    }

    /// <summary>
    /// A new computer: creates the company described in the backup with the backed-up books. The
    /// caller administers it, the backup password carries over, and the file is listed as imported.
    /// Other users are not in a backup (they live in the system database) and are added again.
    /// </summary>
    public async Task<Company> CreateCompanyFromBackupAsync(
        Stream upload, string? password, Guid userId, Edition edition, LicenseLimits limits, CancellationToken ct)
    {
        using var temp = new TempFolder(storage);
        var checkedUpload = CheckUpload(upload, password, temp);
        var profile = checkedUpload.Profile ?? throw new ApiException(StatusCodes.Status422UnprocessableEntity, "BACKUP_PROFILE_MISSING",
            "備份檔沒有公司資料", "這份備份由較早的測試版建立，沒有公司資料。請先建立公司，再到「備份與還原」用「從檔案還原」。");
        CompanyEndpoints.Validate(profile);

        var id = Guid.CreateVersion7();
        var bookPath = storage.CompanyBookPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(bookPath)!);
        BookFiles.Export(checkedUpload.Plain, null, bookPath, books.GetOrCreateKey(id));
        try
        {
            return await db.InWriteTransactionAsync(async () =>
            {
                var existing = await db.Companies.CountAsync(c => c.SandboxOf == null, ct);
                TrialGuard.EnsureCanCreateCompany(edition, existing);
                LicenseGuard.EnsureCanAddBook(limits, existing);

                var now = clock.GetUtcNow();
                var company = new Company
                {
                    Id = id,
                    Edition = edition,
                    DbLocation = bookPath,
                    BackupKeyId = checkedUpload.Key.KeyId,
                    CreatedAt = now,
                    CreatedBy = userId,
                    UpdatedAt = now,
                    UpdatedBy = userId,
                };
                CompanyEndpoints.Apply(company, profile);
                db.Companies.Add(company);
                var role = new UserCompanyRole
                {
                    UserId = userId, CompanyId = id, RoleId = BuiltInRoles.AdministratorId, CanViewSensitive = true,
                    CreatedAt = now, CreatedBy = userId, UpdatedAt = now, UpdatedBy = userId,
                };
                db.UserCompanyRoles.Add(role);
                await db.SaveChangesAsync(ct);
                await audit.AppendAsync("create", "company", id.ToString(), null,
                    new { company = CompanyDto.From(company), source = "backup" }, companyId: id, userId: userId, ct: ct);
                await audit.AppendAsync("create", "user_company_role", $"{userId}/{id}", null,
                    Features.Users.CompanyRoleDto.From(role), companyId: id, userId: userId, ct: ct);
                await RegisterImportAsync(id, checkedUpload, userId, inTransaction: true, ct);
                return company;
            }, ct);
        }
        catch
        {
            books.DeleteBook(id, bookPath);
            throw;
        }
    }

    // ---------- company profile inside the backup ----------

    /// <summary>
    /// Company details live in the system database, not in the book, so each backup carries them in an
    /// extra table of its (encrypted) copy. Restores strip it again before the book is used.
    /// </summary>
    private const string ProfileTable = "llbak_company";

    private static void WriteProfile(string plaintextBook, Company c)
    {
        var profile = new CompanyInput(c.Name, c.ShortName, c.TaxId, c.TaxRegNo, c.OrgType, c.VatType, c.OwnerName, c.Phone, c.Address,
            c.FiscalStartMonth, c.StartPeriod, c.EnforceSeparationOfDuties);
        SqliteSetup.EnsureInitialized();
        using var conn = new SqliteConnection($"Data Source={plaintextBook};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE TABLE {ProfileTable} (json TEXT NOT NULL); INSERT INTO {ProfileTable} (json) VALUES ($json);";
        cmd.Parameters.AddWithValue("$json", System.Text.Json.JsonSerializer.Serialize(profile, LedgerJson.Storage));
        cmd.ExecuteNonQuery();
    }

    private static CompanyInput? ReadAndStripProfile(string plaintextBook)
    {
        SqliteSetup.EnsureInitialized();
        using var conn = new SqliteConnection($"Data Source={plaintextBook};Pooling=False");
        conn.Open();
        using var exists = conn.CreateCommand();
        exists.CommandText = $"SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = '{ProfileTable}';";
        if ((long)exists.ExecuteScalar()! == 0) return null;
        using var read = conn.CreateCommand();
        read.CommandText = $"SELECT json FROM {ProfileTable} LIMIT 1; ";
        var json = read.ExecuteScalar() as string;
        using var drop = conn.CreateCommand();
        drop.CommandText = $"DROP TABLE {ProfileTable};";
        drop.ExecuteNonQuery();
        try
        {
            return json is null ? null : System.Text.Json.JsonSerializer.Deserialize<CompanyInput>(json, LedgerJson.Storage);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static ApiException BackupCorrupt() =>
        new(StatusCodes.Status409Conflict, "BACKUP_CORRUPT", "備份檔已損壞",
            "備份檔內容與建立時不符，可能已損壞或被修改，無法還原。請改用其他日期的備份。");

    private static string SchemaVersionOf(string plaintextBook)
    {
        SqliteSetup.EnsureInitialized();
        using var conn = new SqliteConnection($"Data Source={plaintextBook};Mode=ReadOnly;Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;";
        return cmd.ExecuteScalar() as string ?? "";
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
    }

    /// <summary>Scratch folder for plaintext copies; always deleted.</summary>
    private sealed class TempFolder : IDisposable
    {
        private readonly string _path;

        public TempFolder(StorageOptions storage)
        {
            _path = Path.Combine(storage.TempDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_path);
        }

        public string File(string name) => Path.Combine(_path, name);

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
