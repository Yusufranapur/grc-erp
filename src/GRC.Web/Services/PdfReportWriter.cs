using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace GRC.Web.Services;

/// <summary>BI R1: turns any <see cref="ReportResult"/> into a branded, landscape PDF — the report-side
/// counterpart of the XLSX writer, using the same company branding as the document PDFs.</summary>
public interface IPdfReportWriter
{
    Task<byte[]> WriteAsync(ReportResult report, CancellationToken ct = default);
}

public sealed class PdfReportWriter : IPdfReportWriter
{
    private readonly IAppDbContext _db;
    public PdfReportWriter(IAppDbContext db) => _db = db;

    public async Task<byte[]> WriteAsync(ReportResult report, CancellationToken ct = default)
    {
        var cp = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var company = string.IsNullOrWhiteSpace(cp?.Name) ? "G&R Enterprise" : cp!.Name;
        var brand = string.IsNullOrWhiteSpace(cp?.BrandColor) ? "#2E7BF6" : cp!.BrandColor!.Trim();
        if (!brand.StartsWith('#')) brand = "#" + brand;

        // Hidden columns (row ids for hyperlinks) never reach the page.
        var visible = new List<int>();
        for (var i = 0; i < report.Columns.Count; i++) if (report.Columns[i].Kind != ColKind.Hidden) visible.Add(i);
        var cols = visible.Select(i => report.Columns[i]).ToList();

        var doc = QuestPDF.Fluent.Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(cols.Count > 8 ? PageSizes.A4.Landscape() : PageSizes.A4);
                page.Margin(24);
                page.DefaultTextStyle(t => t.FontSize(8.5f));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Text(company).SemiBold().FontSize(14).FontColor(brand);
                        row.ConstantItem(170).AlignRight().Text(AppTime.Fmt(DateTime.UtcNow, "yyyy-MM-dd HH:mm") + " (Kuwait)").FontSize(8).FontColor("#888");
                    });
                    col.Item().PaddingTop(2).Text(report.Title).SemiBold().FontSize(11);
                    col.Item().PaddingTop(2).Text($"{report.Rows.Count} row(s)").FontSize(8).FontColor("#888");
                    col.Item().PaddingTop(4).LineHorizontal(1).LineColor(brand);
                });

                page.Content().PaddingTop(6).Table(table =>
                {
                    table.ColumnsDefinition(def => { foreach (var _ in cols) def.RelativeColumn(); });
                    table.Header(header =>
                    {
                        foreach (var c in cols)
                        {
                            var cell = header.Cell().Background(brand).Padding(3);
                            (Numeric(c.Kind) ? cell.AlignRight() : cell.AlignLeft())
                                .Text(c.Label).FontColor("#ffffff").SemiBold().FontSize(8);
                        }
                    });
                    var odd = false;
                    foreach (var row in report.Rows)
                    {
                        odd = !odd;
                        for (var c = 0; c < cols.Count; c++)
                        {
                            var src = visible[c];
                            var cell = table.Cell().Background(odd ? "#f6f8fc" : "#ffffff").Padding(3);
                            (Numeric(cols[c].Kind) ? cell.AlignRight() : cell.AlignLeft())
                                .Text(Fmt(src < row.Length ? row[src] : null, cols[c].Kind)).FontSize(8);
                        }
                    }
                    // Totals row for money/number columns.
                    if (report.Rows.Count > 0)
                        for (var c = 0; c < cols.Count; c++)
                        {
                            var kind = cols[c].Kind;
                            var cell = table.Cell().BorderTop(1).BorderColor(brand).Padding(3);
                            if (kind is ColKind.Money or ColKind.Number && !cols[c].NoTotal)
                            {
                                var src = visible[c];
                                decimal sum = 0;
                                foreach (var row in report.Rows)
                                    if (src < row.Length && row[src] is { } v && decimal.TryParse(v.ToString(), out var d)) sum += d;
                                cell.AlignRight().Text(sum.ToString(kind == ColKind.Money ? "#,##0.000" : "#,##0")).SemiBold().FontSize(8);
                            }
                            else cell.Text(c == 0 ? "TOTAL" : "").SemiBold().FontSize(8);
                        }
                });

                page.Footer().Row(row =>
                {
                    row.RelativeItem().Text(company).FontSize(7).FontColor("#999");
                    row.RelativeItem().AlignRight().Text(t => { t.Span("Page ").FontSize(7).FontColor("#999"); t.CurrentPageNumber().FontSize(7).FontColor("#999"); t.Span(" of ").FontSize(7).FontColor("#999"); t.TotalPages().FontSize(7).FontColor("#999"); });
                });
            });
        });
        return doc.GeneratePdf();
    }

    private static bool Numeric(ColKind k) => k is ColKind.Money or ColKind.Number or ColKind.Percent;

    private static string Fmt(object? v, ColKind kind)
    {
        if (v is null) return "";
        return kind switch
        {
            ColKind.Money => decimal.TryParse(v.ToString(), out var m) ? m.ToString("#,##0.000") : v.ToString() ?? "",
            ColKind.Number => decimal.TryParse(v.ToString(), out var n) ? n.ToString("#,##0.###") : v.ToString() ?? "",
            ColKind.Percent => decimal.TryParse(v.ToString(), out var p) ? p.ToString("0.0") + "%" : v.ToString() ?? "",
            ColKind.Date => v is DateTime dt ? dt.ToString("yyyy-MM-dd") : (v.ToString() ?? "").Split('T')[0],
            _ => v.ToString() ?? "",
        };
    }
}
