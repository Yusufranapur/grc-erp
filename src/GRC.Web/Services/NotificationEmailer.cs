using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GRC.Web.Services;

/// <summary>
/// Emails a copy of any in-app notification that hasn't been emailed yet — so every notification the system
/// raises (approval routed to you, your document approved/rejected/returned, an escalation, …) also reaches
/// the user by email. Best-effort + SMTP-gated: a no-op when email is unconfigured, respects the per-user
/// opt-out, never blocks the request that created the notification.
/// </summary>
public interface INotificationEmailer
{
    Task<int> RunOnceAsync(CancellationToken ct = default);
}

public sealed class NotificationEmailer : INotificationEmailer
{
    private readonly IAppDbContext _db;
    private readonly IEmailSender _email;
    private readonly ILogger<NotificationEmailer> _log;
    private readonly string _appUrl;
    public NotificationEmailer(IAppDbContext db, IEmailSender email, ILogger<NotificationEmailer> log, Microsoft.Extensions.Configuration.IConfiguration cfg)
    {
        _db = db; _email = email; _log = log;
        // Same base URL the password-reset emails use — so email deep links (View document / Open approval)
        // land on the public site, not localhost. Falls back to the known prod URL.
        _appUrl = cfg["App:PublicBaseUrl"] ?? "https://cms.mashayeikhconstruction.com/";
    }

    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        if (!await _email.IsConfiguredAsync(ct)) return 0; // email off → notifications stay in-app only

        var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var companyName = string.IsNullOrWhiteSpace(company?.Name) ? "G&R Construction" : company!.Name;
        var brandHex = company?.BrandColor;

        var cutoff = DateTime.UtcNow.AddDays(-3); // never flood-email an old backlog if SMTP is turned on later
        var pending = await _db.Set<Notification>()
            .Include(n => n.User)
            .Where(n => n.EmailedAtUtc == null && n.EmailEligible && n.CreatedAtUtc >= cutoff
                     && n.User != null && n.User.EmailNotificationsEnabled
                     && n.User.Email != null && n.User.Email != "" && n.User.Status == UserStatus.Active)
            .OrderBy(n => n.Id).Take(50).ToListAsync(ct);
        if (pending.Count == 0) return 0;

        var sent = 0;
        foreach (var n in pending)
        {
            var (html, text) = EmailTemplates.BuildNotification(companyName, brandHex, _appUrl, n.User!.FullName, n.Title, n.Body, n.Link);
            var res = await _email.SendHtmlAsync(n.User.Email, n.Title, html, text, ct);
            if (res.Sent) { n.EmailedAtUtc = DateTime.UtcNow; sent++; }
            // Skip a failed recipient and keep going — a single bad address must NOT block everyone else's emails.
            // The failed row stays unsent and is retried next pass until it ages past the 3-day cutoff.
            else _log.LogWarning("Notification email to {Email} failed: {Err}", n.User.Email, res.Error);
        }
        if (sent > 0) await _db.SaveChangesAsync(ct);
        return sent;
    }
}

/// <summary>Background timer that flushes pending notification emails every minute.</summary>
public sealed class NotificationEmailHostedService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<NotificationEmailHostedService> _log;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    public NotificationEmailHostedService(IServiceProvider sp, ILogger<NotificationEmailHostedService> log) { _sp = sp; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(25), stoppingToken); } catch { return; } // let startup + migrations finish
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _sp.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<INotificationEmailer>();
                var n = await svc.RunOnceAsync(stoppingToken);
                if (n > 0) _log.LogInformation("Notification emailer: sent {Count} email(s).", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Notification email pass failed."); }
            try { await Task.Delay(Interval, stoppingToken); } catch { break; }
        }
    }
}
