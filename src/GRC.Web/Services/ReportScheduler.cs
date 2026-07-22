using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Controllers;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>BI R4: identity for scheduled report runs. Company-wide scope by design — schedules are
/// admin-managed (Reports.FullControl) and their recipients are treated as management-level readers.</summary>
internal sealed class ScheduledReportUser : ICurrentUser
{
    public long? UserId => null;
    public string? UserName => "report-scheduler";
    public bool IsAuthenticated => true;
    public bool IsSuperAdmin => true;
    public IReadOnlyCollection<string> Roles => Array.Empty<string>();
    public IReadOnlyCollection<string> Permissions => Array.Empty<string>();
    public bool HasPermission(string permissionCode) => true;
}

/// <summary>Builds a scheduled report and emails it to every recipient. Shared by the background
/// dispatcher and the admin "Send now" action so both paths behave identically.</summary>
public sealed class ReportScheduleRunner
{
    private readonly IAppDbContext _db;
    private readonly IXlsxWriter _xlsx;
    private readonly IPdfReportWriter _pdf;
    private readonly IEmailSender _email;
    public ReportScheduleRunner(IAppDbContext db, IXlsxWriter xlsx, IPdfReportWriter pdf, IEmailSender email)
    { _db = db; _xlsx = xlsx; _pdf = pdf; _email = email; }

    public static DateTime FirstRunUtc()
    {
        // All schedules fire at 06:00 UTC = 09:00 Kuwait; the frequency spaces subsequent runs.
        var slot = DateTime.UtcNow.Date.AddHours(6);
        return slot <= DateTime.UtcNow ? slot.AddDays(1) : slot;
    }

    public static DateTime NextRunUtc(DateTime after, ScheduleFrequency freq)
    {
        var next = after;
        while (next <= DateTime.UtcNow)
            next = freq switch
            {
                ScheduleFrequency.Daily => next.AddDays(1),
                ScheduleFrequency.Weekly => next.AddDays(7),
                ScheduleFrequency.Monthly => next.AddMonths(1),
                _ => next.AddMonths(3),
            };
        return next;
    }

    public async Task<string> RunAsync(ReportSchedule s, CancellationToken ct)
    {
        if (!ReportsController.Catalog.Any(c => c.Key == s.ReportKey)) return $"Unknown report '{s.ReportKey}'";

        long? projectId = null; string? status = null; long? refId = null;
        if (!string.IsNullOrWhiteSpace(s.FiltersJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(s.FiltersJson);
                if (doc.RootElement.TryGetProperty("projectId", out var pj) && pj.ValueKind == JsonValueKind.Number) projectId = pj.GetInt64();
                if (doc.RootElement.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String) status = st.GetString();
                if (doc.RootElement.TryGetProperty("refId", out var rf) && rf.ValueKind == JsonValueKind.Number) refId = rf.GetInt64();
            }
            catch { /* malformed saved filters: run unfiltered rather than fail the schedule */ }
        }
        // The date window trails the frequency, so each mail covers roughly one period.
        var from = s.Frequency switch
        {
            ScheduleFrequency.Daily => DateTime.UtcNow.AddDays(-1),
            ScheduleFrequency.Weekly => DateTime.UtcNow.AddDays(-7),
            ScheduleFrequency.Monthly => DateTime.UtcNow.AddMonths(-1),
            _ => DateTime.UtcNow.AddMonths(-3),
        };

        // Reports are built outside the HTTP pipeline with system scope (see ScheduledReportUser).
        var builder = new ReportsController(_db, new ScheduledReportUser(), _xlsx, _pdf);
        var rep = await builder.BuildAsync(s.ReportKey, projectId, from, null, status, refId, ct);
        if (rep is null) return $"Unknown report '{s.ReportKey}'";

        var isPdf = string.Equals(s.Format, "pdf", StringComparison.OrdinalIgnoreCase);
        var bytes = isPdf ? await _pdf.WriteAsync(rep, ct) : await _xlsx.WriteAsync(rep, ct);
        var fileName = $"{rep.Key}-{AppTime.Fmt(DateTime.UtcNow, "yyyyMMdd")}.{(isPdf ? "pdf" : "xlsx")}";
        var mime = isPdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        var subject = $"{rep.Title} — scheduled report ({AppTime.Fmt(DateTime.UtcNow, "yyyy-MM-dd")})";
        var html = $"<p>Attached: <b>{rep.Title}</b> · {rep.Rows.Count} row(s) · generated {AppTime.Fmt(DateTime.UtcNow, "yyyy-MM-dd HH:mm")} (Kuwait).</p>" +
                   "<p style='color:#888'>Automatic report from G&amp;R Enterprise. Manage schedules under System → Scheduled Reports.</p>";

        var recipients = s.Recipients.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (recipients.Length == 0) return "No recipients configured";
        var sent = 0; string? lastError = null;
        foreach (var to in recipients)
        {
            var res = await _email.SendHtmlWithAttachmentAsync(to, subject, html, null, fileName, bytes, mime, ct);
            if (res.Sent) sent++; else lastError = res.Error;
        }
        return sent == recipients.Length
            ? $"Sent to {sent} recipient(s)"
            : $"Sent {sent}/{recipients.Length} — last error: {lastError}";
    }
}

/// <summary>Background dispatcher: every 5 minutes, runs schedules whose NextRunUtc has passed and
/// advances them by their frequency. Failures are recorded on the schedule, never thrown.</summary>
public sealed class ReportScheduleHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ReportScheduleHostedService> _log;
    public ReportScheduleHostedService(IServiceScopeFactory scopes, ILogger<ReportScheduleHostedService> log)
    { _scopes = scopes; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(60), ct);   // let the app warm up / migrate first
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
                var runner = scope.ServiceProvider.GetRequiredService<ReportScheduleRunner>();
                var due = await db.Set<ReportSchedule>()
                    .Where(x => x.IsActive && x.NextRunUtc <= DateTime.UtcNow)
                    .OrderBy(x => x.NextRunUtc).Take(20).ToListAsync(ct);
                foreach (var s in due)
                {
                    string result;
                    try { result = await runner.RunAsync(s, ct); }
                    catch (Exception ex) { result = "Failed: " + ex.Message; _log.LogWarning(ex, "Scheduled report {Key} failed", s.ReportKey); }
                    s.LastRunUtc = DateTime.UtcNow;
                    s.LastResult = result.Length > 480 ? result[..480] : result;
                    s.NextRunUtc = ReportScheduleRunner.NextRunUtc(s.NextRunUtc, s.Frequency);
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _log.LogWarning(ex, "Report schedule sweep failed"); }
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
        }
    }
}
