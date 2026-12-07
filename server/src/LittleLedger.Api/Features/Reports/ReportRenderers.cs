using System.Globalization;
using ClosedXML.Excel;
using LittleLedger.Core.Reports;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LittleLedger.Api.Features.Reports;

/// <summary>
/// Number formats shared by the PDF and Excel output (05-ui-spec.md): thousands separators,
/// negatives in parentheses, never red. A report shows cents only when some amount has them.
/// </summary>
internal static class ReportFormat
{
    public static bool HasCents(ReportDocument d) =>
        d.Columns.Select((c, i) => (c, i)).Where(x => x.c.Kind == ColumnKind.Amount)
            .Any(x => d.Rows.Any(r => r.Cells[x.i].Amount is { } a && a != decimal.Truncate(a)));

    public static string Amount(decimal amount, bool cents)
    {
        var text = decimal.Abs(amount).ToString(cents ? "#,0.00" : "#,0", CultureInfo.InvariantCulture);
        return amount < 0 ? $"({text})" : text;
    }

    public static string Percent(decimal value) =>
        value < 0 ? $"({decimal.Abs(value).ToString("0.00", CultureInfo.InvariantCulture)})" : value.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Cell(ReportCell cell, ColumnKind kind, bool cents) => cell.Amount is { } a
        ? kind == ColumnKind.Percent ? Percent(a) : Amount(a, cents)
        : cell.Text ?? "";

    public static string ExcelFormat(ColumnKind kind, bool cents) => kind == ColumnKind.Percent
        ? "0.00;(0.00)"
        : cents ? "#,##0.00;(#,##0.00)" : "#,##0;(#,##0)";
}

/// <summary>PDF via QuestPDF. Chinese text needs a Traditional Chinese font from the operating system.</summary>
internal static class ReportPdf
{
    /// <summary>Windows, macOS, then Linux (Noto). See docs/00-decisions.md for bundling a font later.</summary>
    public static readonly string[] Fonts = ["Microsoft JhengHei", "PingFang TC", "Noto Sans CJK TC", "Noto Sans TC"];

    private static readonly Lazy<string[]> Available = new(() =>
    {
        var installed = QuestPDF.Drawing.FontManager.GetSystemFonts().Concat(QuestPDF.Drawing.FontManager.GetRegisteredFonts())
            .Select(f => f.FamilyName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Fonts.Where(installed.Contains).ToArray();
    });

    /// <summary>False when none of <see cref="Fonts"/> is installed: the PDF would come out as empty boxes.</summary>
    public static bool HasChineseFont => Available.Value.Length > 0;

    /// <summary>試用版 PDF 浮水印 (T4, 01-product-and-trial.md 驗收 10); licensed editions get none.</summary>
    public const string TrialWatermark = "小帳房 試用版";

    public static byte[] Render(ReportDocument d, DateTimeOffset printedAt, string? watermark = null)
    {
        var cents = ReportFormat.HasCents(d);
        var printed = $"列印時間 {ReportBuilder.Roc(DateOnly.FromDateTime(printedAt.DateTime))} {printedAt:HH:mm}";
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(d.Landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(1.5f, Unit.Centimetre);
            page.DefaultTextStyle(t => t.FontFamily(Available.Value).FontSize(9));

            page.Header().PaddingBottom(6).Column(col =>
            {
                col.Item().AlignCenter().Text(d.CompanyName).FontSize(14).Bold();
                col.Item().AlignCenter().Text(d.Title).FontSize(13).Bold();
                col.Item().AlignCenter().Text(d.PeriodText);
                col.Item().AlignRight().Text(ReportDocument.Unit).FontSize(8);
            });

            page.Content().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    foreach (var c in d.Columns)
                    {
                        switch (c.Kind)
                        {
                            case ColumnKind.Amount: cols.RelativeColumn(1.6f); break;
                            case ColumnKind.Percent: cols.RelativeColumn(0.7f); break;
                            default: cols.RelativeColumn(c.Key is "name" or "memo" or "partner" ? 3.2f : c.Key is "date" or "entryNo" or "code" ? 1.2f : c.Key == "side" ? 0.8f : 0.9f); break;
                        }
                    }
                });
                table.Header(h =>
                {
                    foreach (var c in d.Columns)
                    {
                        var cell = h.Cell().BorderBottom(1).PaddingVertical(3).PaddingHorizontal(2);
                        (c.Kind != ColumnKind.Text ? cell.AlignRight() : c.Key == "side" ? cell.AlignCenter() : cell.AlignLeft()).Text(c.Header).Bold();
                    }
                });
                foreach (var row in d.Rows)
                {
                    // A heading alone on its row (a ledger's account) spans the whole width.
                    var span = row.Style == RowStyle.Section && row.Cells.Skip(1).All(c => c.Amount is null && string.IsNullOrEmpty(c.Text));
                    for (var i = 0; i < d.Columns.Count; i++)
                    {
                        var col = d.Columns[i];
                        var cell = table.Cell();
                        if (span) cell = cell.ColumnSpan((uint)d.Columns.Count);
                        var container = cell.PaddingVertical(2).PaddingHorizontal(2);
                        if (row.Style == RowStyle.Total) container = container.BorderTop(0.75f);
                        else if (row.Style == RowStyle.Subtotal) container = container.BorderTop(0.25f);
                        if (col.Key == "name")
                            container = container.PaddingLeft(2 + row.Level * 10);
                        container = col.Kind != ColumnKind.Text ? container.AlignRight() : col.Key == "side" ? container.AlignCenter() : container.AlignLeft();
                        var text = container.Text(ReportFormat.Cell(row.Cells[i], col.Kind, cents));
                        if (row.Style is RowStyle.Section or RowStyle.Total) text.Bold();
                        if (span) break;
                    }
                }
            });

            // Footer; in the trial, the watermark sits in the bottom-right corner above it, in the margin,
            // so it never covers a figure.
            page.Footer().Column(col =>
            {
                if (watermark is not null)
                    col.Item().AlignRight().Text(watermark).FontSize(16).Bold().FontColor(Colors.Grey.Medium);
                col.Item().Row(r =>
                {
                    r.RelativeItem().Text(printed).FontSize(8);
                    r.RelativeItem().AlignRight().Text(t =>
                    {
                        t.DefaultTextStyle(s => s.FontSize(8));
                        t.Span("第 ");
                        t.CurrentPageNumber();
                        t.Span(" 頁，共 ");
                        t.TotalPages();
                        t.Span(" 頁");
                    });
                });
            });
        })).GeneratePdf();
    }
}

/// <summary>Excel via ClosedXML: amounts are numbers (formatted, not text) so they can be summed.</summary>
internal static class ReportExcel
{
    public static byte[] Render(ReportDocument d)
    {
        var cents = ReportFormat.HasCents(d);
        using var book = new XLWorkbook();
        var ws = book.Worksheets.Add(d.Title);
        var last = d.Columns.Count;

        void Title(int row, string text, double size, bool bold)
        {
            var range = ws.Range(row, 1, row, last).Merge();
            range.Value = text;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Font.FontSize = size;
            range.Style.Font.Bold = bold;
        }
        Title(1, d.CompanyName, 14, true);
        Title(2, d.Title, 13, true);
        Title(3, d.PeriodText, 11, false);
        var unit = ws.Range(4, 1, 4, last).Merge();
        unit.Value = ReportDocument.Unit;
        unit.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        const int headerRow = 5;
        for (var i = 0; i < last; i++)
        {
            var c = ws.Cell(headerRow, i + 1);
            c.Value = d.Columns[i].Header;
            c.Style.Font.Bold = true;
            c.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            c.Style.Alignment.Horizontal = d.Columns[i].Kind == ColumnKind.Text ? XLAlignmentHorizontalValues.Left : XLAlignmentHorizontalValues.Right;
        }

        var r = headerRow + 1;
        foreach (var row in d.Rows)
        {
            for (var i = 0; i < last; i++)
            {
                var kind = d.Columns[i].Kind;
                var cell = ws.Cell(r, i + 1);
                var value = row.Cells[i];
                if (value.Amount is { } a)
                {
                    cell.Value = a;
                    cell.Style.NumberFormat.Format = ReportFormat.ExcelFormat(kind, cents);
                }
                else if (value.Text is { } t)
                {
                    cell.Value = t;
                    if (d.Columns[i].Key == "name") cell.Style.Alignment.Indent = row.Level;
                }
                if (row.Style is RowStyle.Section or RowStyle.Total) cell.Style.Font.Bold = true;
                if (row.Style == RowStyle.Total) cell.Style.Border.TopBorder = XLBorderStyleValues.Thin;
                if (row.Style == RowStyle.Subtotal) cell.Style.Border.TopBorder = XLBorderStyleValues.Hair;
            }
            r++;
        }

        ws.SheetView.FreezeRows(headerRow);
        ws.Columns(1, last).AdjustToContents(headerRow, r);
        for (var i = 1; i <= last; i++)
            if (ws.Column(i).Width < 10) ws.Column(i).Width = 10;
        ws.PageSetup.PageOrientation = d.Landscape ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        ws.PageSetup.SetRowsToRepeatAtTop(headerRow, headerRow);

        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }
}
