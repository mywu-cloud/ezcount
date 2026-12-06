using System.Globalization;
using System.Text;
using LittleLedger.Core.Accounting;
using LittleLedger.Core.Validation;

namespace LittleLedger.Core.Banking;

/// <summary>One row of a bank statement: positive amount = money in (存入), negative = out (支出).</summary>
public sealed record StatementRow(int RowNumber, DateOnly Date, string Description, decimal Amount, decimal? Balance);

public sealed record StatementParseResult(IReadOnlyList<StatementRow> Rows, IReadOnlyList<string> Errors);

/// <summary>
/// 對帳單 CSV (B5). Taiwanese banks export different layouts, so columns are found by their
/// header names: 日期, 摘要, either 支出＋存入 or a signed 金額, and optionally 餘額. Dates may be 民國
/// or 西元; amounts may have thousands separators. Rows with problems are reported by row number
/// and skipped; nothing is imported when the header itself cannot be understood.
/// </summary>
public static class BankStatementCsv
{
    public const int MaxRows = 10_000;
    public const int MaxDescriptionLength = 200;

    private static readonly string[] DateHeaders = ["交易日期", "帳務日期", "記帳日", "日期", "交易日"];
    private static readonly string[] DescriptionHeaders = ["摘要", "說明", "交易說明", "備註", "交易摘要"];
    private static readonly string[] OutHeaders = ["支出金額", "支出", "提款金額", "提款", "轉出"];
    private static readonly string[] InHeaders = ["存入金額", "存入", "存款金額", "存款", "轉入"];
    private static readonly string[] AmountHeaders = ["金額", "交易金額"];
    private static readonly string[] BalanceHeaders = ["餘額", "結餘", "帳戶餘額"];

    /// <summary>UTF-8 (with or without BOM) when valid, otherwise Big5 as most Taiwanese bank exports are.</summary>
    public static string Decode(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(950).GetString(bytes);
        }
    }

    public static StatementParseResult Parse(string text)
    {
        var records = ReadRecords(text);
        var errors = new List<string>();
        var headerIndex = records.FindIndex(r => Find(r, DateHeaders) >= 0 && (Find(r, AmountHeaders) >= 0 || Find(r, InHeaders) >= 0 || Find(r, OutHeaders) >= 0));
        if (headerIndex < 0)
            return new([], ["找不到標題列。對帳單 CSV 要有「日期」欄，以及「金額」或「支出」「存入」欄；請從網路銀行匯出 CSV 後直接匯入，不要刪除標題列。"]);
        var header = records[headerIndex];
        int date = Find(header, DateHeaders), desc = Find(header, DescriptionHeaders), outCol = Find(header, OutHeaders),
            inCol = Find(header, InHeaders), amount = Find(header, AmountHeaders), balance = Find(header, BalanceHeaders);
        if (amount < 0 && (outCol < 0 || inCol < 0))
            return new([], ["對帳單要有「金額」欄（存入為正、支出為負），或同時有「支出」與「存入」兩欄。"]);

        var rows = new List<StatementRow>();
        for (var i = headerIndex + 1; i < records.Count; i++)
        {
            var r = records[i];
            var rowNumber = i + 1;
            if (r.All(string.IsNullOrWhiteSpace)) continue;
            if (rows.Count >= MaxRows)
            {
                errors.Add($"超過 {MaxRows} 列，第 {rowNumber} 列以後沒有匯入；請分段匯出。");
                break;
            }
            var d = RocDate.Parse(Cell(r, date));
            if (d is null)
            {
                // Banks often append a summary line such as 「合計」 without a date.
                errors.Add($"第 {rowNumber} 列：日期「{Cell(r, date)}」看不懂，已略過。");
                continue;
            }
            decimal value;
            if (amount >= 0)
            {
                if (!TryMoney(Cell(r, amount), out value))
                {
                    errors.Add($"第 {rowNumber} 列：金額「{Cell(r, amount)}」看不懂，已略過。");
                    continue;
                }
            }
            else
            {
                var okOut = TryMoney(Cell(r, outCol), out var o, allowEmpty: true);
                var okIn = TryMoney(Cell(r, inCol), out var n, allowEmpty: true);
                if (!okOut || !okIn || o < 0 || n < 0)
                {
                    errors.Add($"第 {rowNumber} 列：支出或存入金額看不懂，已略過。");
                    continue;
                }
                if (o != 0 && n != 0)
                {
                    errors.Add($"第 {rowNumber} 列：同時有支出與存入，已略過，請手動確認。");
                    continue;
                }
                value = n - o;
            }
            if (value == 0)
            {
                errors.Add($"第 {rowNumber} 列：金額為 0，已略過。");
                continue;
            }
            if (!RoundingRules.IsMoney(value) || Math.Abs(value) > JournalEngine.MaxLineAmount)
            {
                errors.Add($"第 {rowNumber} 列：金額「{value}」超過範圍或小數位數過多，已略過。");
                continue;
            }
            decimal? bal = null;
            if (balance >= 0 && !string.IsNullOrWhiteSpace(Cell(r, balance)))
            {
                if (TryMoney(Cell(r, balance), out var b)) bal = b;
                else errors.Add($"第 {rowNumber} 列：餘額「{Cell(r, balance)}」看不懂，只匯入金額。");
            }
            var text1 = desc >= 0 ? Cell(r, desc).Trim() : "";
            rows.Add(new StatementRow(rowNumber, d.Value, text1.Length > MaxDescriptionLength ? text1[..MaxDescriptionLength] : text1, value, bal));
        }
        return new(rows, errors);
    }

    private static int Find(IReadOnlyList<string> row, string[] names)
    {
        foreach (var name in names)
        {
            for (var i = 0; i < row.Count; i++)
            {
                if (row[i].Trim().Replace(" ", "").Replace("(元)", "").Replace("（元）", "") == name) return i;
            }
        }
        return -1;
    }

    private static string Cell(IReadOnlyList<string> row, int index) => index >= 0 && index < row.Count ? row[index] : "";

    private static bool TryMoney(string text, out decimal value, bool allowEmpty = false)
    {
        var s = text.Trim().Replace(",", "").Replace("NT$", "").Replace("$", "").Replace(" ", "");
        if (s.Length == 0)
        {
            value = 0;
            return allowEmpty;
        }
        var negative = false;
        if (s.StartsWith('(') && s.EndsWith(')'))
        {
            negative = true;
            s = s[1..^1];
        }
        if (s.EndsWith('-'))
        {
            negative = true;
            s = s[..^1];
        }
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) return false;
        if (negative) value = -value;
        return true;
    }

    /// <summary>RFC 4180 records: quoted fields may hold commas, quotes ("") and line breaks.</summary>
    private static List<List<string>> ReadRecords(string text)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { record.Add(field.ToString()); field.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n')
            {
                record.Add(field.ToString());
                field.Clear();
                records.Add(record);
                record = [];
            }
            else field.Append(c);
        }
        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }
        return records;
    }
}
