using System.Globalization;
using System.Text;

namespace LittleLedger.Core.Withholding;

/// <summary>憑單填發方式 (所得資料第 26 欄).</summary>
public enum SlipIssueMethod
{
    /// <summary>1 免填發.</summary>
    NotRequired = 1,
    /// <summary>2 電子憑單.</summary>
    Electronic = 2,
    /// <summary>3 紙本憑單.</summary>
    Paper = 3,
}

/// <summary>The 扣繳單位 (申報單位) of the file.</summary>
public sealed record MediaFiler(
    string TaxOfficeCode, string TaxId, string Name, string Address, string OwnerName, string? UnitTaxRegNo,
    string ContactName, string ContactPhone, string? ContactEmail, SlipIssueMethod IssueMethod);

/// <summary>One non-void withholding payment of the year, with the payee's ID number decrypted.</summary>
public sealed record MediaPayment(
    string DocNo, IncomeType Type, string PayeeId, string PayeeName, string PayeeAddress, DateOnly PayDate,
    string PeriodFrom, string PeriodTo, decimal Gross, decimal Tax, string? DetailCode, bool Posted);

/// <summary>Why the file cannot be produced, in words the user can act on.</summary>
public sealed record MediaProblem(string Field, string Message, string? DocNo = null);

public sealed record MediaSlip(
    string Serial, string FormatCode, string PayeeId, string PayeeName, string PayeeAddress, string Period, decimal Gross, decimal Tax, string DetailCode);

public sealed record MediaResult(string FileName, byte[] Content, IReadOnlyList<MediaSlip> Slips, IReadOnlyList<MediaProblem> Problems)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// 年度扣繳媒體檔 (.U8) per the 綜合所得稅資料電子申報作業要點 — see docs/specs/withholding-u8-114.md, which
/// still has to be checked word by word against the original before real filing. UTF-8 without BOM, fields
/// separated by "|", records ended by CRLF: 所得資料 (one per 憑單), then one 申報書 per 所得類別, then the
/// 申報單位基本資料. Pure: the caller loads, decrypts and supplies everything.
/// </summary>
public static class WithholdingMediaFile
{
    public const string SoftwareMark = "B";
    public const string LineEnd = "\r\n";
    private const decimal MaxAmount = 999_999_999_999m;

    /// <summary>所得類別 and 類別區分 of the 申報書 for each format.</summary>
    public static (string Category, string SubCategory) Category(IncomeType type) => type switch
    {
        IncomeType.SalaryNonFixed => ("3", ""),
        IncomeType.Professional => ("2", "1"),
        IncomeType.Royalty => ("2", "2"),
        IncomeType.Interest => ("4", ""),
        IncomeType.Rent => ("5", "1"),
        IncomeType.Prize => ("8", ""),
        _ => ("A", ""),
    };

    public static string RocYear(int year) => (year - 1911).ToString("000", CultureInfo.InvariantCulture);

    public static string FileName(string taxId, int year) => $"{taxId}.{RocYear(year)}.U8";

    public static MediaResult Build(int year, MediaFiler filer, IReadOnlyList<MediaPayment> payments, DateOnly fileDate)
    {
        var problems = new List<MediaProblem>();
        CheckFiler(filer, problems);
        var inYear = payments.Where(p => p.PayDate.Year == year).ToList();
        if (inYear.Count == 0) problems.Add(new MediaProblem("year", $"民國 {RocYear(year)} 年沒有扣繳付款，不需要產生媒體檔。"));
        foreach (var p in inYear) CheckPayment(p, problems);

        // One 憑單 per payee, format and 第 11 欄 (e.g. two rented houses are two slips).
        var groups = inYear
            .GroupBy(p => (p.Type, p.PayeeId, Detail: p.DetailCode ?? ""))
            .Select(g => new
            {
                g.Key.Type, g.Key.PayeeId, g.Key.Detail, Latest = g.OrderBy(p => p.PayDate).ThenBy(p => p.DocNo, StringComparer.Ordinal).Last(),
                From = g.Min(p => p.PeriodFrom)!, To = g.Max(p => p.PeriodTo)!, Gross = g.Sum(p => p.Gross), Tax = g.Sum(p => p.Tax),
            })
            .OrderBy(g => Category(g.Type).Category, StringComparer.Ordinal)
            .ThenBy(g => Category(g.Type).SubCategory, StringComparer.Ordinal)
            .ThenBy(g => g.PayeeId, StringComparer.Ordinal)
            .ThenBy(g => g.Detail, StringComparer.Ordinal)
            .ToList();
        foreach (var g in groups.Where(g => g.Gross > MaxAmount))
            problems.Add(new MediaProblem("gross", $"{g.Latest.PayeeName} 的年度給付總額超過媒體檔可容納的 12 位數。"));

        var slips = groups.Select((g, i) => new MediaSlip(
            i.ToString("00000000", CultureInfo.InvariantCulture), WithholdingRules.FormatCode(g.Type), g.PayeeId, g.Latest.PayeeName,
            g.Latest.PayeeAddress, Period(g.From) + Period(g.To), g.Gross, g.Tax, g.Detail)).ToList();
        if (problems.Count > 0) return new MediaResult(FileName(filer.TaxId, year), [], slips, problems);

        var roc = RocYear(year);
        var sb = new StringBuilder();
        void Line(params string[] fields) => sb.Append(string.Join('|', fields)).Append(LineEnd);

        foreach (var (s, g) in slips.Zip(groups))
        {
            Line(filer.TaxOfficeCode, s.Serial, filer.TaxId, "", s.FormatCode, s.PayeeId, "0",
                Amount(s.Gross), Amount(s.Tax), Amount(s.Gross - s.Tax), s.DetailCode, "", "", SoftwareMark, "",
                roc, s.PayeeName, s.PayeeAddress, s.Period, g.Type == IncomeType.SalaryNonFixed ? "0" : "",
                "", "", "", "", "", ((int)filer.IssueMethod).ToString(CultureInfo.InvariantCulture), "", "", "", "",
                fileDate.ToString("MMdd", CultureInfo.InvariantCulture), "");
        }

        var fileDay = RocYear(fileDate.Year) + fileDate.ToString("MMdd", CultureInfo.InvariantCulture);
        foreach (var c in slips.Zip(groups).GroupBy(x => Category(x.Second.Type)))
        {
            var items = c.ToList();
            Line(filer.TaxOfficeCode, "ZZ000001", filer.TaxId, "9", "1", "1", c.Key.Category, c.Key.SubCategory,
                items.Count.ToString(CultureInfo.InvariantCulture), Amount(items.Sum(x => x.First.Gross)), Amount(items.Sum(x => x.First.Tax)),
                filer.UnitTaxRegNo ?? "", "", "", "", roc, fileDay, items[0].First.Serial, items[^1].First.Serial,
                "", "", "", "", "", "", "");
        }

        Line(filer.TaxOfficeCode, "", filer.TaxId, "1", filer.Name, filer.Address, filer.OwnerName, filer.ContactName, filer.ContactPhone,
            filer.ContactEmail ?? "", filer.UnitTaxRegNo ?? "", "", "1", "", "N", "", "N", filer.OwnerName);

        return new MediaResult(FileName(filer.TaxId, year), new UTF8Encoding(false).GetBytes(sb.ToString()), slips, problems);
    }

    private static void CheckFiler(MediaFiler f, List<MediaProblem> problems)
    {
        if (!WithholdingCodes.IsTaxOffice(f.TaxOfficeCode))
            problems.Add(new MediaProblem("taxOfficeCode", "請選擇公司所在地的國稅局稽徵機關（分局或稽徵所）。"));
        if (f.TaxId is not { Length: 8 } || !f.TaxId.All(char.IsAsciiDigit))
            problems.Add(new MediaProblem("taxId", "公司還沒有統一編號，請到「公司資料」填寫後再產生。"));
        if (f.UnitTaxRegNo is not null && !WithholdingCodes.IsUnitTaxRegNo(f.UnitTaxRegNo))
            problems.Add(new MediaProblem("unitTaxRegNo", "扣繳單位稅籍編號是 9 碼：前 4 碼數字、第 5 碼數字或 F、G、H、P、後 4 碼數字。"));
        Text(f.Name, "companyName", "公司名稱", 50, problems, required: true);
        Text(f.Address, "companyAddress", "公司地址", 26, problems, required: true, hint: "媒體檔的申報單位地址最多 26 個字，請到「公司資料」縮短（例如省略里鄰）。");
        Text(f.OwnerName, "ownerName", "負責人姓名", 20, problems, required: true, hint: "請到「公司資料」填寫負責人姓名（最多 20 個字）。");
        Text(f.ContactName, "contactName", "聯絡人姓名", 20, problems, required: true);
        Text(f.ContactPhone, "contactPhone", "聯絡電話", 15, problems, required: true);
        Text(f.ContactEmail, "contactEmail", "電子郵件", 30, problems, required: false);
        if (!Enum.IsDefined(f.IssueMethod)) problems.Add(new MediaProblem("issueMethod", "請選擇憑單填發方式。"));
    }

    private static void CheckPayment(MediaPayment p, List<MediaProblem> problems)
    {
        if (!p.Posted)
            problems.Add(new MediaProblem("status", $"{p.DocNo} 還沒過帳。請先審核過帳，或作廢不要申報的付款。", p.DocNo));
        if (WithholdingCodes.CheckDetailCode(p.Type, p.DetailCode) is { } detail)
            problems.Add(new MediaProblem("detailCode", $"{p.DocNo}（{p.PayeeName}）：{detail}", p.DocNo));
        if (p.Gross < 0 || p.Tax < 0 || decimal.Truncate(p.Gross) != p.Gross || decimal.Truncate(p.Tax) != p.Tax)
            problems.Add(new MediaProblem("gross", $"{p.DocNo} 的金額要是不為負數的整數元。", p.DocNo));
        if (p.PayeeName.Length < 2 || p.PayeeName.Length > 50 || HasBreak(p.PayeeName))
            problems.Add(new MediaProblem("payeeName", $"{p.DocNo} 的所得人姓名要 2～50 個字，且不能有「|」或換行。", p.DocNo));
        if (string.IsNullOrWhiteSpace(p.PayeeAddress) || p.PayeeAddress.Length > 100 || HasBreak(p.PayeeAddress))
            problems.Add(new MediaProblem("payeeAddress", $"{p.DocNo}（{p.PayeeName}）的地址要填寫，最多 100 個字，且不能有「|」或換行。", p.DocNo));
    }

    private static void Text(string? value, string field, string label, int max, List<MediaProblem> problems, bool required, string? hint = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (required) problems.Add(new MediaProblem(field, hint ?? $"請填寫{label}。"));
            return;
        }
        if (value.Length > max) problems.Add(new MediaProblem(field, hint ?? $"{label}最多 {max} 個字。"));
        else if (HasBreak(value)) problems.Add(new MediaProblem(field, $"{label}不能有「|」或換行。"));
    }

    private static bool HasBreak(string s) => s.IndexOfAny(['|', '\r', '\n']) >= 0;

    /// <summary>"2026-03" → "11503".</summary>
    private static string Period(string yearMonth) => RocYear(int.Parse(yearMonth[..4], CultureInfo.InvariantCulture)) + yearMonth[5..7];

    private static string Amount(decimal value) => decimal.Truncate(value).ToString("0", CultureInfo.InvariantCulture);
}
