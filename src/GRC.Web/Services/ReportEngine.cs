using ClosedXML.Excel;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

// Hidden (BI R1): carries a row's entity id for hyperlinks/drill — never rendered, exported or totalled.
public enum ColKind { Text, Number, Money, Date, Percent, Hidden }

/// <summary>LinkSlug (BI R1): when set, the SPA renders this column's cells as deep links
/// "#{LinkSlug}/{id}", taking the id from the hidden column named "{Key}Id".
/// NoTotal (QA M-11): suppress the TOTAL/summary for a non-additive column (running balance, cumulative) — summing
/// a running balance produces an official-looking but meaningless figure.</summary>
public sealed record ReportColumn(string Key, string Label, ColKind Kind, string? LinkSlug = null, bool NoTotal = false);

/// <summary>A finished tabular report: typed columns + rows (each row is a cell array aligned to Columns).
/// Cells are raw values (decimal/DateTime/string/bool/null) — the JSON view and the XLSX writer both format by <see cref="ColKind"/>.</summary>
public sealed class ReportResult
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public List<ReportColumn> Columns { get; init; } = new();
    public List<object?[]> Rows { get; init; } = new();
}

/// <summary>Turns a <see cref="ReportResult"/> into a branded, styled .xlsx workbook.</summary>
public interface IXlsxWriter
{
    Task<byte[]> WriteAsync(ReportResult report, CancellationToken ct = default);
}

public sealed class ClosedXmlWriter : IXlsxWriter
{
    private readonly IAppDbContext _db;
    public ClosedXmlWriter(IAppDbContext db) => _db = db;

    public async Task<byte[]> WriteAsync(ReportResult report, CancellationToken ct = default)
    {
        var profile = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var company = string.IsNullOrWhiteSpace(profile?.Name) ? "G&R Construction" : profile!.Name;
        var brand = ParseColor(profile?.BrandColor) ?? XLColor.FromHtml("#3B4CB8");

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Report");
        // Hidden columns (row ids for hyperlinks/drill) never reach the sheet.
        var visible = new List<int>();
        for (var i = 0; i < report.Columns.Count; i++) if (report.Columns[i].Kind != ColKind.Hidden) visible.Add(i);
        var cols = visible.Select(i => report.Columns[i]).ToList();
        var nCols = Math.Max(1, cols.Count);

        // ── Title band ──
        ws.Cell(1, 1).Value = company;
        ws.Range(1, 1, 1, nCols).Merge().Style.Font.SetBold().Font.SetFontSize(14).Fill.SetBackgroundColor(brand);
        ws.Range(1, 1, 1, nCols).Style.Font.SetFontColor(XLColor.White).Alignment.SetVertical(XLAlignmentVerticalValues.Center);
        ws.Row(1).Height = 22;

        ws.Cell(2, 1).Value = report.Title;
        ws.Range(2, 1, 2, nCols).Merge().Style.Font.SetBold().Font.SetFontSize(12);
        ws.Cell(3, 1).Value = $"Generated {AppTime.Fmt(DateTime.UtcNow, "yyyy-MM-dd HH:mm")} (Kuwait) · {report.Rows.Count} row(s)";
        ws.Range(3, 1, 3, nCols).Merge().Style.Font.SetFontColor(XLColor.Gray).Font.SetItalic();

        const int headerRow = 5;

        // Defensive: a report with no columns (wrong key / malformed definition) still produces a readable sheet
        // rather than an empty header band with a merged-but-blank cell.
        if (cols.Count == 0)
        {
            ws.Cell(headerRow, 1).Value = "(no columns to display)";
            ws.Cell(headerRow, 1).Style.Font.SetItalic().Font.SetFontColor(XLColor.Gray);
            ws.Columns().AdjustToContents();
            using var emptyMs = new MemoryStream();
            wb.SaveAs(emptyMs);
            return emptyMs.ToArray();
        }

        // ── Header ──
        for (var c = 0; c < cols.Count; c++)
        {
            var cell = ws.Cell(headerRow, c + 1);
            cell.Value = cols[c].Label;
            cell.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(brand);
            cell.Style.Alignment.SetHorizontal(NumericKind(cols[c].Kind) ? XLAlignmentHorizontalValues.Right : XLAlignmentHorizontalValues.Left);
        }

        // ── Data ──
        var r = headerRow + 1;
        foreach (var row in report.Rows)
        {
            for (var c = 0; c < cols.Count; c++)
            {
                var src = visible[c];
                var cell = ws.Cell(r, c + 1);
                SetCell(cell, src < row.Length ? row[src] : null, cols[c].Kind);
            }
            r++;
        }

        // ── Totals row for numeric/money columns ──
        if (report.Rows.Count > 0)
        {
            var totalRow = r;
            var anyTotal = false;
            for (var c = 0; c < cols.Count; c++)
            {
                var kind = cols[c].Kind;
                if ((kind is ColKind.Money or ColKind.Number) && !cols[c].NoTotal)
                {
                    var src = visible[c];
                    decimal sum = 0;
                    foreach (var row in report.Rows)
                        if (src < row.Length && row[src] is { } v && decimal.TryParse(v.ToString(), out var d)) sum += d;
                    var cell = ws.Cell(totalRow, c + 1);
                    cell.Value = sum;
                    cell.Style.NumberFormat.Format = kind == ColKind.Money ? "#,##0.000" : "#,##0";
                    anyTotal = true;
                }
            }
            if (anyTotal)
            {
                ws.Cell(totalRow, 1).Value = "TOTAL";
                ws.Range(totalRow, 1, totalRow, nCols).Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin);
            }
        }

        ws.SheetView.FreezeRows(headerRow);
        ws.Columns().AdjustToContents();
        foreach (var col in ws.ColumnsUsed())          // cap very wide text columns so the sheet stays readable
            if (col.Width > 60) col.Width = 60;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static bool NumericKind(ColKind k) => k is ColKind.Money or ColKind.Number or ColKind.Percent;

    private static void SetCell(IXLCell cell, object? value, ColKind kind)
    {
        if (value is null) { cell.Value = ""; return; }
        switch (kind)
        {
            case ColKind.Money:
                cell.Value = ToDecimal(value); cell.Style.NumberFormat.Format = "#,##0.000"; break;
            case ColKind.Number:
                cell.Value = ToDecimal(value); cell.Style.NumberFormat.Format = "#,##0"; break;
            case ColKind.Percent:
                cell.Value = ToDecimal(value); cell.Style.NumberFormat.Format = "0.0\"%\""; break;
            case ColKind.Date:
                if (value is DateTime dt) { cell.Value = dt; cell.Style.DateFormat.Format = "yyyy-MM-dd"; } // MM = month; mm would be minutes
                else cell.Value = value.ToString();
                break;
            default:
                cell.Value = value.ToString(); break;
        }
    }

    private static decimal ToDecimal(object v) => decimal.TryParse(v.ToString(), out var d) ? d : 0m;

    private static XLColor? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return XLColor.FromHtml(hex.StartsWith('#') ? hex : "#" + hex); } catch { return null; }
    }
}
