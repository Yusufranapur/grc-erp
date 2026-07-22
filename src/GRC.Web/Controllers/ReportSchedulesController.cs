using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ── BI R4: admin-managed scheduled report emails ──
// Reports.FullControl only: scheduled runs use company-wide scope, so this stays a management feature.
[ApiController]
[Route("api/v1/report-schedules")]
[HasPermission("Reports.FullControl")]
public class ReportSchedulesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ReportScheduleRunner _runner;
    public ReportSchedulesController(IAppDbContext db, ReportScheduleRunner runner) { _db = db; _runner = runner; }

    public record SaveReq(string? reportKey, string? frequency, string? recipients, string? format,
        long? projectId, string? status, bool isActive = true);

    private static string TitleOf(string key) =>
        ReportsController.Catalog.FirstOrDefault(c => c.Key == key)?.Title ?? key;

    private static object Dto(ReportSchedule s)
    {
        long? projectId = null; string? status = null;
        if (!string.IsNullOrWhiteSpace(s.FiltersJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(s.FiltersJson);
                if (doc.RootElement.TryGetProperty("projectId", out var pj) && pj.ValueKind == JsonValueKind.Number) projectId = pj.GetInt64();
                if (doc.RootElement.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String) status = st.GetString();
            }
            catch { }
        }
        return new
        {
            id = s.Id, reportKey = s.ReportKey, reportTitle = TitleOf(s.ReportKey),
            frequency = s.Frequency.ToString(), recipients = s.Recipients, format = s.Format,
            projectId, status, isActive = s.IsActive,
            nextRunUtc = s.NextRunUtc, lastRunUtc = s.LastRunUtc, lastResult = s.LastResult,
        };
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var rows = await _db.Set<ReportSchedule>().AsNoTracking().OrderBy(x => x.ReportKey).ThenBy(x => x.Id).ToListAsync(ct);
        return Ok(new { data = rows.Select(Dto), total = rows.Count });
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var s = await _db.Set<ReportSchedule>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return s is null ? NotFound() : Ok(Dto(s));
    }

    private static ProblemDetails? Validate(SaveReq req, out ScheduleFrequency freq)
    {
        freq = ScheduleFrequency.Weekly;
        if (string.IsNullOrWhiteSpace(req.reportKey) || !ReportsController.Catalog.Any(c => c.Key == req.reportKey))
            return new ProblemDetails { Title = "Pick a report from the catalog.", Status = 400 };
        if (string.IsNullOrWhiteSpace(req.recipients) || !req.recipients.Contains('@'))
            return new ProblemDetails { Title = "Enter at least one recipient email address.", Status = 400 };
        if (!Enum.TryParse(req.frequency, true, out freq))
            return new ProblemDetails { Title = "Pick a frequency (Daily / Weekly / Monthly / Quarterly).", Status = 400 };
        if (req.format is not (null or "" or "xlsx" or "pdf"))
            return new ProblemDetails { Title = "Format must be xlsx or pdf.", Status = 400 };
        return null;
    }

    private static string? BuildFilters(SaveReq req)
    {
        if (req.projectId is null && string.IsNullOrWhiteSpace(req.status)) return null;
        var map = new Dictionary<string, object>();
        if (req.projectId is { } p) map["projectId"] = p;
        if (!string.IsNullOrWhiteSpace(req.status)) map["status"] = req.status!;
        return JsonSerializer.Serialize(map);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveReq req, CancellationToken ct)
    {
        if (Validate(req, out var freq) is { } bad) return BadRequest(bad);
        var s = new ReportSchedule
        {
            ReportKey = req.reportKey!.Trim(), Frequency = freq,
            Recipients = req.recipients!.Trim(), Format = string.IsNullOrWhiteSpace(req.format) ? "xlsx" : req.format!,
            FiltersJson = BuildFilters(req), IsActive = req.isActive,
            NextRunUtc = ReportScheduleRunner.FirstRunUtc(),
        };
        _db.Set<ReportSchedule>().Add(s);
        await _db.SaveChangesAsync(ct);
        return Ok(Dto(s));
    }

    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, [FromBody] SaveReq req, CancellationToken ct)
    {
        var s = await _db.Set<ReportSchedule>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        if (Validate(req, out var freq) is { } bad) return BadRequest(bad);
        // Changing the frequency must reset the next run to the correct next slot for the NEW cadence — otherwise a
        // Monthly→Daily switch would still wait up to a month for the old slot to pass.
        if (s.Frequency != freq) s.NextRunUtc = ReportScheduleRunner.NextRunUtc(ReportScheduleRunner.FirstRunUtc(), freq);
        s.ReportKey = req.reportKey!.Trim();
        s.Frequency = freq;
        s.Recipients = req.recipients!.Trim();
        s.Format = string.IsNullOrWhiteSpace(req.format) ? "xlsx" : req.format!;
        s.FiltersJson = BuildFilters(req);
        s.IsActive = req.isActive;
        await _db.SaveChangesAsync(ct);
        return Ok(Dto(s));
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var s = await _db.Set<ReportSchedule>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        _db.Set<ReportSchedule>().Remove(s);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>Send this schedule's report immediately (also the SMTP smoke test for schedules).</summary>
    [HttpPost("{id:long}/run")]
    public async Task<IActionResult> RunNow(long id, CancellationToken ct)
    {
        var s = await _db.Set<ReportSchedule>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        var result = await _runner.RunAsync(s, ct);
        s.LastRunUtc = DateTime.UtcNow;
        s.LastResult = result.Length > 480 ? result[..480] : result;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, result });
    }
}
