using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace GRC.Web.Services;

// ════════════════════════ CENTRALIZED PDF / DOCUMENT ENGINE ════════════════════════
// THE single document-generation platform service. Every module builds a plain DocumentModel
// and calls IDocumentEngine.Render — no module renders PDFs independently. Branding is pulled
// from the company master at render time (so branding changes flow into all future documents),
// the status watermark + approval stamp + QR verification are applied centrally for every document.

public sealed class DocColumn
{
    public string Header { get; set; } = "";
    public float Width { get; set; } = 1;     // relative width
    public bool AlignRight { get; set; }
    public DocColumn() { }
    public DocColumn(string h, float w = 1, bool right = false) { Header = h; Width = w; AlignRight = right; }
}

public sealed class DocTable
{
    public List<DocColumn> Columns { get; set; } = new();
    public List<string[]> Rows { get; set; } = new();
}

public sealed class DocSection
{
    public string Caption { get; set; } = "";
    public DocTable Table { get; set; } = new();
}

/// <summary>Embedded photo evidence (site surveys, daily reports) — rendered as a captioned grid.</summary>
public sealed record DocPhoto(byte[] Bytes, string? Caption);

/// <summary>A captured on-site signature image (e.g. surveyor / client rep on a site survey).</summary>
public sealed record DocFieldSignature(byte[] Png, string Label);

public sealed class ApprovalStamp
{
    public string ApprovedBy { get; set; } = "";
    public string? Role { get; set; }
    public string? Date { get; set; }
    public string? Level { get; set; }
}

public sealed class DocumentModel
{
    public string DocType { get; set; } = "Document";   // e.g. "Quotation"
    public string Title { get; set; } = "DOCUMENT";      // big heading
    public string DocNo { get; set; } = "";
    public int Revision { get; set; }
    public string Status { get; set; } = "Draft";
    public List<KeyValuePair<string, string>> Meta { get; set; } = new();   // Client / Project / Date / Created by…
    public List<string> BillTo { get; set; } = new();                       // Bill-To address panel (from client master)
    public List<string> ShipTo { get; set; } = new();                       // Ship-To / delivery address panel (from project)
    public List<string> BodyParagraphs { get; set; } = new();               // prose body (certificates / letters / RFI)
    public DocTable? Table { get; set; }
    public List<DocSection> Sections { get; set; } = new();                 // extra captioned tables (e.g. daily report)
    public List<KeyValuePair<string, string>> Totals { get; set; } = new(); // Subtotal / VAT / Grand total
    public string? Terms { get; set; }
    public string? Notes { get; set; }
    public ApprovalStamp? Stamp { get; set; }            // shown when the document is approved
    public string? VerifyUrl { get; set; }               // encoded into the QR code
    public List<string> Signatories { get; set; } = new() { "Prepared by", "Reviewed by", "Approved by" };

    // ── Audience (Internal Copy vs Client Copy) — set centrally by DocumentAudience.ApplyAsync ──
    public string Audience { get; set; } = DocumentAudience.Internal;  // legacy default = today's full render
    public string DocKey { get; set; } = "";             // stable type key ("Quotation","Boq","PurchaseOrder",…)
    public bool HideStatus { get; set; }                 // client copies: no status in header, no watermark
    public InternalDocInfo? InternalInfo { get; set; }   // document-control payload (internal copies only)
    public PdfTemplateOptions? Options { get; set; }     // admin template options for (DocKey × Audience)
    public string? DeepLinkUrl { get; set; }             // clickable "open in ERP" hyperlink (internal copies only)
    public List<DocPhoto> Photos { get; set; } = new();  // photo-evidence grid (2 per row, captions)
    public List<DocFieldSignature> FieldSignatures { get; set; } = new(); // on-site captured signatures
}

public interface IDocumentEngine
{
    byte[] Render(DocumentModel model);
}

/// <summary>
/// Registers an Arabic-capable font with QuestPDF so Arabic text shapes correctly instead of rendering as
/// tofu (□□□). The hosts are Windows (dev + IIS prod), so we register a system font that ships with Windows
/// and covers Arabic (Tahoma/Arial/Segoe UI). Its family name is then used as a fallback in the default text
/// style — Latin uses the primary font, Arabic characters fall through to this one.
/// </summary>
public static class PdfFonts
{
    private static bool _done;
    public static string? ArabicFamily { get; private set; }

    public static void EnsureRegistered()
    {
        if (_done) return;
        _done = true;
        var candidates = new[]
        {
            (Path: @"C:\Windows\Fonts\tahoma.ttf",  Family: "Tahoma"),   // excellent Arabic coverage
            (Path: @"C:\Windows\Fonts\arial.ttf",   Family: "Arial"),
            (Path: @"C:\Windows\Fonts\segoeui.ttf", Family: "Segoe UI"),
        };
        foreach (var (path, family) in candidates)
        {
            try
            {
                if (!System.IO.File.Exists(path)) continue;
                using var fs = System.IO.File.OpenRead(path);
                QuestPDF.Drawing.FontManager.RegisterFont(fs);
                ArabicFamily = family;
                return;
            }
            catch { /* try the next candidate */ }
        }
    }
}

public sealed class PdfDocumentEngine : IDocumentEngine
{
    private readonly IAppDbContext _db;
    public PdfDocumentEngine(IAppDbContext db) { _db = db; }

    private const string Brand = "#3B4CB8";

    // Status → watermark colour (faint).
    private static string WatermarkColor(string status) => status switch
    {
        "Approved" => "#1FA971",
        "Rejected" or "Cancelled" => "#D9534F",
        "UnderReview" or "Under Review" => "#E0A800",
        "Expired" => "#8A6D3B",
        _ => "#8089A8",
    };
    private static string WatermarkText(string status) => status switch
    {
        "UnderReview" => "UNDER REVIEW",
        _ => status.ToUpperInvariant(),
    };

    public byte[] Render(DocumentModel m)
    {
        var cp = _db.Set<CompanyProfile>().AsNoTracking().FirstOrDefault();
        var companyName = cp?.Name ?? "G&R Construction";
        var address = cp?.Address;
        var taxNo = cp?.TaxNumber;
        var brand = string.IsNullOrWhiteSpace(cp?.BrandColor) ? Brand : cp!.BrandColor!.Trim();   // branding master colour
        var logo = Bytes(cp?.Logo);
        var stampImg = Bytes(cp?.StampImage);
        var signImg = Bytes(cp?.SignatureImage);
        var bgLogo = Bytes(cp?.BackgroundLogo);
        var bgOpacity = Math.Clamp(cp?.BackgroundLogoOpacity ?? 50, 0, 100);    // % visibility of the background logo
        var contact = string.Join("    ", new[] { cp?.Phone, cp?.Email, cp?.Website }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var generated = AppTime.FmtLong(DateTime.UtcNow);   // Kuwait time (+3) — system display timezone

        // ── Audience resolution: internal copies add document control + watermark; client copies stay clean.
        //    isInternal keys off InternalInfo (set only by DocumentAudience.ApplyAsync) so legacy callers
        //    that never ran the audience step render exactly as before. ──
        var opt = m.Options ?? new PdfTemplateOptions();
        var isInternal = m.InternalInfo is not null;
        if (!string.IsNullOrWhiteSpace(opt.ExtraTerms))
            m.Terms = string.IsNullOrWhiteSpace(m.Terms) ? opt.ExtraTerms : m.Terms + "\n" + opt.ExtraTerms;
        var qr = m.VerifyUrl is null || !opt.ShowQr ? null : QrPng(m.VerifyUrl);

        var doc = QuestPDF.Fluent.Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                // Font fallback chain: Latin uses Lato (QuestPDF's bundled default); any Arabic characters
                // fall through to the registered Arabic-capable family. DirectionAuto lays out Arabic runs
                // right-to-left while leaving Latin/numeric text left-to-right.
                page.DefaultTextStyle(t =>
                {
                    var s = t.FontSize(9.5f).FontColor("#222");
                    return PdfFonts.ArabicFamily is { } af ? s.FontFamily(Fonts.Lato, af).DirectionAuto() : s;
                });

                // ── Status watermark — INTERNAL COPIES ONLY (Draft / Approved / Rejected / Under Review).
                //    Client copies never carry a watermark; the generic (legacy) render doesn't either. ──
                if (isInternal && opt.Watermark)
                {
                    var wmText = WatermarkText(m.Status);
                    var wmSize = wmText.Length > 9 ? 58 : 84;
                    page.Foreground()
                        .OffsetX(90).OffsetY(560)
                        .Rotate(-35)
                        .Text(wmText).FontSize(wmSize).Black().FontColor("#26" + WatermarkColor(m.Status).TrimStart('#'));
                }

                // ── Optional faint background logo (branding master) — shown behind the content.
                //    No status watermark on client copies (removed per requirement); status still appears in the header. ──
                if (bgLogo is not null && bgOpacity > 0)
                {
                    // Configurable visibility: a translucent white veil over the logo dims it to bgOpacity%.
                    // NOTE: QuestPDF parses 8-digit hex as #AARRGGBB (alpha FIRST). The veil is white,
                    // so the alpha goes in front: "#" + alpha + "FFFFFF". (Alpha last → opaque yellow box.)
                    var veilAlpha = (int)Math.Round((1 - bgOpacity / 100.0) * 255);
                    page.Background().AlignCenter().AlignMiddle().Width(380).Layers(layers =>
                    {
                        layers.PrimaryLayer().Image(bgLogo).FitWidth();
                        if (veilAlpha > 0) layers.Layer().Background("#" + veilAlpha.ToString("X2") + "FFFFFF");
                    });
                }

                // ── Branding header (pulled from the company master) ──
                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            if (logo is not null) c.Item().Height(42).AlignLeft().Image(logo).FitHeight();
                            else c.Item().Text(companyName).FontSize(17).Bold().FontColor(brand);
                            if (logo is not null) c.Item().PaddingTop(2).Text(companyName).FontSize(9).SemiBold().FontColor("#444");
                            if (!string.IsNullOrWhiteSpace(address)) c.Item().Text(address!).FontSize(8).FontColor("#666");
                            if (!string.IsNullOrWhiteSpace(taxNo)) c.Item().Text("Tax No: " + taxNo).FontSize(8).FontColor("#666");
                            if (!string.IsNullOrWhiteSpace(contact)) c.Item().Text(contact).FontSize(8).FontColor("#666");
                        });
                        row.ConstantItem(220).Column(c =>
                        {
                            c.Item().AlignRight().Text(m.Title).FontSize(20).Bold().FontColor("#1f2a67");
                            c.Item().AlignRight().Text($"No: {m.DocNo}    Rev: {m.Revision:00}").FontSize(9).SemiBold();
                            if (!m.HideStatus)                                     // client copies: no workflow status
                                c.Item().AlignRight().PaddingTop(3).Text(t =>
                                {
                                    t.Span("Status: ");
                                    t.Span(m.Status).Bold().FontColor(WatermarkColor(m.Status));
                                });
                            if (isInternal)
                                c.Item().AlignRight().PaddingTop(3)
                                    .Text("INTERNAL COPY — DOCUMENT CONTROL").FontSize(7.5f).Bold().FontColor("#D9534F");
                        });
                    });
                    col.Item().PaddingTop(6).LineHorizontal(1.2f).LineColor(brand);
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    // ── Meta grid (Client / Project / Date / Created by …) ──
                    if (m.Meta.Count > 0)
                        col.Item().PaddingBottom(8).Border(0.75f).BorderColor("#d7dbec").Padding(8).Row(row =>
                        {
                            var half = (m.Meta.Count + 1) / 2;
                            void MetaCol(IContainer c, IEnumerable<KeyValuePair<string, string>> items) =>
                                c.Column(cc => { foreach (var kv in items) cc.Item().Text(t => { t.Span(kv.Key + ": ").SemiBold(); t.Span(kv.Value ?? ""); }); });
                            MetaCol(row.RelativeItem(), m.Meta.Take(half));
                            MetaCol(row.RelativeItem().PaddingLeft(12), m.Meta.Skip(half));
                        });

                    // ── Bill To / Ship To address panels (commercial documents) ──
                    if (m.BillTo.Count > 0 || m.ShipTo.Count > 0)
                        col.Item().PaddingBottom(8).Row(row =>
                        {
                            void Panel(IContainer c, string title, List<string> lines)
                            {
                                if (lines.Count == 0) { c.Column(_ => { }); return; }
                                c.Border(0.75f).BorderColor("#d7dbec").Padding(8).Column(cc =>
                                {
                                    cc.Item().PaddingBottom(2).Text(title).SemiBold().FontSize(8.5f).FontColor(brand);
                                    foreach (var l in lines) cc.Item().Text(l).FontSize(9);
                                });
                            }
                            Panel(row.RelativeItem(), "BILL TO", m.BillTo);
                            Panel(row.RelativeItem().PaddingLeft(12), "SHIP TO", m.ShipTo);
                        });

                    // ── Body paragraphs (certificates / prose documents) ──
                    foreach (var p in m.BodyParagraphs)
                        col.Item().PaddingBottom(6).Text(p).FontSize(10).LineHeight(1.45f);

                    // ── Main line-item table ──
                    if (m.Table is { Columns.Count: > 0 })
                        col.Item().Element(c => RenderTable(c, m.Table, brand));

                    // ── Totals ──
                    if (m.Totals.Count > 0)
                        col.Item().PaddingTop(6).AlignRight().Width(230).Column(c =>
                        {
                            foreach (var kv in m.Totals)
                            {
                                var bold = kv.Key.Contains("Grand", StringComparison.OrdinalIgnoreCase) || kv.Key.Contains("Total", StringComparison.OrdinalIgnoreCase);
                                c.Item().Row(r =>
                                {
                                    r.RelativeItem().Text(kv.Key).SemiBold();
                                    var v = r.ConstantItem(110).AlignRight().Text(kv.Value);
                                    if (bold) v.Bold();
                                });
                            }
                        });

                    // ── Additional captioned tables (e.g. daily report: labour + equipment) ──
                    foreach (var s in m.Sections)
                    {
                        col.Item().PaddingTop(10).Text(s.Caption).SemiBold().FontColor(brand);
                        if (s.Table is { Columns.Count: > 0 }) col.Item().PaddingTop(3).Element(c => RenderTable(c, s.Table, brand));
                    }

                    if (!string.IsNullOrWhiteSpace(m.Terms))
                        col.Item().PaddingTop(12).Column(c =>
                        {
                            c.Item().Text("Terms & Conditions").SemiBold().FontColor(brand);
                            c.Item().Text(m.Terms!).FontSize(8.5f).FontColor("#444");
                        });

                    // ── Photo evidence grid (site surveys / field reports): 2 per row with captions ──
                    if (m.Photos.Count > 0)
                    {
                        col.Item().PaddingTop(12).Text("Photo evidence").SemiBold().FontColor(brand);
                        for (var pi = 0; pi < m.Photos.Count; pi += 2)
                        {
                            var pair = m.Photos.Skip(pi).Take(2).ToList();
                            col.Item().PaddingTop(6).Row(pr =>
                            {
                                foreach (var ph in pair)
                                    pr.RelativeItem().PaddingRight(8).Column(pc =>
                                    {
                                        try { pc.Item().MaxHeight(180).Image(ph.Bytes).FitArea(); }
                                        catch { pc.Item().Text("(unreadable image)").FontSize(8).FontColor("#888"); }
                                        if (!string.IsNullOrWhiteSpace(ph.Caption)) pc.Item().PaddingTop(2).Text(ph.Caption!).FontSize(7.5f).FontColor("#666");
                                    });
                                if (pair.Count == 1) pr.RelativeItem(); // keep the single photo at half width
                            });
                        }
                    }

                    // ── On-site captured signatures (surveyor / client rep) ──
                    if (m.FieldSignatures.Count > 0)
                        col.Item().PaddingTop(14).Row(fr =>
                        {
                            foreach (var fs in m.FieldSignatures)
                                fr.RelativeItem().PaddingRight(14).Column(fc =>
                                {
                                    try { fc.Item().Height(46).AlignLeft().Image(fs.Png).FitHeight(); }
                                    catch { fc.Item().Height(46); }
                                    fc.Item().LineHorizontal(0.75f).LineColor("#999");
                                    fc.Item().PaddingTop(3).Text(fs.Label).FontSize(8).FontColor("#666");
                                });
                        });

                    // ── Approval stamp + QR verification ──
                    col.Item().PaddingTop(16).Row(row =>
                    {
                        row.RelativeItem().AlignLeft().Column(c =>
                        {
                            if (m.Stamp is { } s)
                                c.Item().Width(250).Border(1.5f).BorderColor("#1FA971").Background("#1FA97108").Padding(8).Column(cc =>
                                {
                                    cc.Item().Text("APPROVED").FontSize(13).Bold().FontColor("#1FA971");
                                    cc.Item().Text(t => { t.Span("Approved by: ").SemiBold(); t.Span(s.ApprovedBy); });
                                    if (!string.IsNullOrWhiteSpace(s.Role)) cc.Item().Text(t => { t.Span("Role: ").SemiBold(); t.Span(s.Role!); });
                                    if (!string.IsNullOrWhiteSpace(s.Date)) cc.Item().Text(t => { t.Span("Date: ").SemiBold(); t.Span(s.Date!); });
                                    if (!string.IsNullOrWhiteSpace(s.Level)) cc.Item().Text(t => { t.Span("Approval level: ").SemiBold(); t.Span(s.Level!); });
                                });
                            // Company signature + stamp images (branding master) — shown whenever configured.
                            if (opt.ShowCompanySignature && (signImg is not null || stampImg is not null))
                                c.Item().PaddingTop(6).Row(ir =>
                                {
                                    if (signImg is not null) ir.ConstantItem(120).Column(sc => { sc.Item().Height(40).AlignLeft().Image(signImg).FitHeight(); sc.Item().Text("Authorized signature").FontSize(7).FontColor("#888"); });
                                    if (stampImg is not null) ir.ConstantItem(90).PaddingLeft(10).AlignLeft().Image(stampImg).FitWidth();
                                });
                        });
                        if (qr is not null)
                            row.ConstantItem(110).AlignRight().Column(c =>
                            {
                                c.Item().AlignRight().Width(84).Image(qr);
                                c.Item().AlignRight().Text("Scan to verify").FontSize(7).FontColor("#888");
                            });
                    });

                    // ── Signature area ──
                    col.Item().PaddingTop(28).Row(row =>
                    {
                        foreach (var sig in m.Signatories)
                            row.RelativeItem().PaddingRight(14).Column(c =>
                            {
                                c.Item().LineHorizontal(0.75f).LineColor("#999");
                                c.Item().PaddingTop(3).Text(sig).FontSize(8).FontColor("#666");
                            });
                    });

                    // ════════ INTERNAL COPY ONLY — Document Control panel + Client Acceptance ════════
                    if (isInternal && m.InternalInfo is { } info)
                    {
                        col.Item().PaddingTop(18).Column(dc =>
                        {
                            dc.Item().PaddingBottom(2).Text("DOCUMENT CONTROL — INTERNAL COPY").FontSize(10).Bold().FontColor("#D9534F");
                            dc.Item().LineHorizontal(1f).LineColor("#D9534F");

                            // Facts grid (document status / approval status / submitted / approved / level / revision).
                            if (info.Facts.Count > 0)
                                // NOTE: QuestPDF 8-digit hex = #AARRGGBB (alpha FIRST) — faint red tint.
                                dc.Item().PaddingTop(6).Border(0.75f).BorderColor("#e7c9c9").Background("#08D9534F").Padding(8).Row(row =>
                                {
                                    var half = (info.Facts.Count + 1) / 2;
                                    void FactCol(IContainer c, IEnumerable<KeyValuePair<string, string>> items) =>
                                        c.Column(cc => { foreach (var kv in items) cc.Item().Text(t => { t.Span(kv.Key + ": ").SemiBold(); t.Span(kv.Value ?? ""); }); });
                                    FactCol(row.RelativeItem(), info.Facts.Take(half));
                                    FactCol(row.RelativeItem().PaddingLeft(12), info.Facts.Skip(half));
                                });

                            // Deep link — clickable in PDF viewers; internal copies only (never on client copies).
                            if (!string.IsNullOrEmpty(m.DeepLinkUrl))
                                dc.Item().PaddingTop(6).Hyperlink(m.DeepLinkUrl)
                                    .Text("Open this document in G&R Enterprise").FontSize(8.5f).Underline().FontColor(brand);

                            if (opt.ShowApprovalTrail && info.ApprovalTrail is { Rows.Count: > 0 })
                            {
                                dc.Item().PaddingTop(8).Text("Approval history").SemiBold().FontColor(brand);
                                dc.Item().PaddingTop(3).Element(c => RenderTable(c, info.ApprovalTrail, brand));
                            }
                            if (opt.ShowRevisionHistory && info.Revisions is { Rows.Count: > 0 })
                            {
                                dc.Item().PaddingTop(8).Text("Revision history").SemiBold().FontColor(brand);
                                dc.Item().PaddingTop(3).Element(c => RenderTable(c, info.Revisions, brand));
                            }
                            if (opt.ShowAuditInfo && info.Audit is { Rows.Count: > 0 })
                            {
                                dc.Item().PaddingTop(8).Text("Audit information").SemiBold().FontColor(brand);
                                dc.Item().PaddingTop(3).Element(c => RenderTable(c, info.Audit, brand));
                            }

                            // Client acceptance — signed copy retained by the company as proof of acceptance.
                            if (opt.ShowClientSignature)
                                dc.Item().PaddingTop(12).Border(1f).BorderColor("#8089A8").Padding(10).Column(cs =>
                                {
                                    cs.Item().Text("CLIENT ACCEPTANCE").FontSize(10).Bold().FontColor("#1f2a67");
                                    cs.Item().PaddingBottom(6).Text("Received and accepted by the Client. This signed copy is retained by the company as proof of acceptance and approval.").FontSize(7.5f).FontColor("#666");
                                    void SigLine(ColumnDescriptor c2, string label) => c2.Item().PaddingTop(14).Row(r =>
                                    {
                                        r.ConstantItem(95).Text(label).FontSize(8.5f).SemiBold();
                                        r.RelativeItem().PaddingTop(9).LineHorizontal(0.75f).LineColor("#999");
                                    });
                                    cs.Item().Row(r =>
                                    {
                                        r.RelativeItem().Column(cc => { SigLine(cc, "Client name"); SigLine(cc, "Signature"); SigLine(cc, "Remarks"); });
                                        r.RelativeItem().PaddingLeft(18).Column(cc => { SigLine(cc, "Company stamp"); SigLine(cc, "Date"); });
                                    });
                                });
                        });
                    }
                });

                // ── Footer: branding + page numbers ──
                page.Footer().Column(col =>
                {
                    col.Item().PaddingTop(4).LineHorizontal(0.5f).LineColor("#d7dbec");
                    col.Item().PaddingTop(3).Row(row =>
                    {
                        row.RelativeItem().Text($"{companyName} · {m.DocType} {m.DocNo} (Rev {m.Revision:00}) · Generated {generated}").FontSize(7).FontColor("#999");
                        row.ConstantItem(120).AlignRight().Text(t =>
                        {
                            t.DefaultTextStyle(s => s.FontSize(7).FontColor("#999"));
                            t.Span("Page "); t.CurrentPageNumber(); t.Span(" of "); t.TotalPages();
                        });
                    });
                    if (isInternal)
                        col.Item().Text("INTERNAL COPY — for company records and document control. Not for client issue.").FontSize(7).Bold().FontColor("#D9534F");
                    if (!string.IsNullOrWhiteSpace(opt.FooterText))
                        col.Item().Text(opt.FooterText!).FontSize(7).FontColor("#999");
                });
            });
        });

        return doc.GeneratePdf();
    }

    private static void RenderTable(IContainer container, DocTable t, string brand)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(def => { foreach (var c in t.Columns) def.RelativeColumn(c.Width); });
            table.Header(header =>
            {
                foreach (var c in t.Columns)
                {
                    var cell = header.Cell().Background(brand).Padding(5);
                    (c.AlignRight ? cell.AlignRight() : cell.AlignLeft()).Text(c.Header).FontColor("#fff").SemiBold().FontSize(9);
                }
            });
            foreach (var r in t.Rows)
                for (var i = 0; i < t.Columns.Count; i++)
                {
                    var c = t.Columns[i];
                    var cell = table.Cell().BorderBottom(0.5f).BorderColor("#e8eaf2").Padding(5);
                    (c.AlignRight ? cell.AlignRight() : cell.AlignLeft()).Text(i < r.Length ? r[i] : "").FontSize(9);
                }
        });
    }

    // Decode a base64 data-URI (or raw base64) into image bytes; null/invalid → null (graceful).
    private static byte[]? Bytes(string? dataUri)
    {
        if (string.IsNullOrWhiteSpace(dataUri)) return null;
        var s = dataUri;
        var idx = s.IndexOf("base64,", StringComparison.Ordinal);
        if (idx >= 0) s = s[(idx + 7)..];
        try { return Convert.FromBase64String(s.Trim()); } catch { return null; }
    }

    private static byte[] QrPng(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(10);
    }
}
