using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// Admin configuration of the PDF template options per (document type × audience) — Internal Copy and
/// Client Copy configured independently. Stored as AppSetting JSON rows (key "pdf.template.{docKey}.{audience}"),
/// read by the document engine at render time. The per-audience visibility FLOOR (client copies can never show
/// workflow data) is enforced in code — these options can only narrow what an audience sees, never widen it.
/// </summary>
[ApiController]
[Route("api/v1/pdf-templates")]
public class PdfTemplatesController : ControllerBase
{
    private readonly IAppDbContext _db;
    public PdfTemplatesController(IAppDbContext db) { _db = db; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public record AudienceDto(string Key, bool WorkflowVisible, bool InternalPermRequired);
    public record SaveInput(PdfTemplateOptions Options);

    [HttpGet, HasPermission("Settings.Read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var saved = await _db.Set<AppSetting>().AsNoTracking()
            .Where(s => s.Category == "PdfTemplates").ToListAsync(ct);

        var templates = new Dictionary<string, Dictionary<string, PdfTemplateOptions>>();
        foreach (var (key, _) in DocumentAudience.DocCatalog)
        {
            var per = new Dictionary<string, PdfTemplateOptions>();
            foreach (var aud in DocumentAudience.Profiles.Keys)
            {
                var row = saved.FirstOrDefault(s => s.Key == $"pdf.template.{key}.{aud}");
                PdfTemplateOptions opt;
                try { opt = row?.Value is { } v ? JsonSerializer.Deserialize<PdfTemplateOptions>(v, Json) ?? new() : new(); }
                catch { opt = new(); }
                per[aud] = opt;
            }
            templates[key] = per;
        }

        return Ok(new
        {
            docs = DocumentAudience.DocCatalog.Select(d => new { key = d.Key, label = d.Label }),
            audiences = DocumentAudience.Profiles.Select(p => new AudienceDto(p.Key, p.Value.WorkflowVisible, p.Value.InternalPermRequired)),
            templates,
        });
    }

    [HttpPut("{docKey}/{audience}"), HasPermission("Settings.Edit")]
    public async Task<IActionResult> Save(string docKey, string audience, [FromBody] SaveInput input, CancellationToken ct)
    {
        if (!DocumentAudience.DocCatalog.Any(d => d.Key == docKey))
            return BadRequest(new ProblemDetails { Title = "Unknown document type" });
        if (!DocumentAudience.Profiles.ContainsKey(audience))
            return BadRequest(new ProblemDetails { Title = "Unknown audience" });
        if (input?.Options is null) return BadRequest(new ProblemDetails { Title = "Missing options" });

        var key = $"pdf.template.{docKey}.{audience}";
        var row = await _db.Set<AppSetting>().FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) { row = new AppSetting { Key = key, Category = "PdfTemplates" }; _db.Set<AppSetting>().Add(row); }
        row.Value = JsonSerializer.Serialize(input.Options, Json);
        await _db.SaveChangesAsync(ct);
        return Ok(new { saved = true, key });
    }

    /// <summary>Reset one (docKey, audience) back to the built-in defaults.</summary>
    [HttpDelete("{docKey}/{audience}"), HasPermission("Settings.Edit")]
    public async Task<IActionResult> Reset(string docKey, string audience, CancellationToken ct)
    {
        var key = $"pdf.template.{docKey}.{audience}";
        var row = await _db.Set<AppSetting>().FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is not null) { _db.Set<AppSetting>().Remove(row); await _db.SaveChangesAsync(ct); }
        return Ok(new { reset = true, key });
    }
}
