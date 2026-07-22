using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Notification = GRC.Domain.Entities.Notification;   // disambiguate from FirebaseAdmin.Messaging.Notification (unused)

namespace GRC.Web.Services;

/// <summary>
/// Sends Web Push (Firebase Cloud Messaging) to a user's registered browsers. Fully gated: a no-op unless
/// the service-account file is present AND an admin turned push on. Dead/expired tokens FCM reports are
/// pruned so we never keep pushing to a browser that revoked permission.
/// </summary>
public interface IPushSender
{
    bool Configured { get; }
    /// <summary>Push one notification to every device token of a user. Returns how many were delivered.</summary>
    Task<int> PushToUserAsync(long userId, string title, string body, string? link, CancellationToken ct = default);
}

public sealed class FcmPushSender : IPushSender
{
    private readonly IAppDbContext _db;
    private readonly ILogger<FcmPushSender> _log;
    private readonly string _appUrl;
    private static FirebaseMessaging? _messaging;   // one FirebaseApp per process
    private static bool _initTried;
    private static readonly object _gate = new();

    public FcmPushSender(IAppDbContext db, IConfiguration cfg, ILogger<FcmPushSender> log)
    {
        _db = db; _log = log;
        _appUrl = (cfg["App:PublicBaseUrl"] ?? "https://cms.mashayeikhconstruction.com/").TrimEnd('/') + "/";
        EnsureInit(cfg, log);
    }

    public bool Configured => _messaging is not null;

    // Initialize the default FirebaseApp from the service-account JSON once; tolerate a missing file (push stays off).
    private static void EnsureInit(IConfiguration cfg, ILogger log)
    {
        if (_initTried) return;
        lock (_gate)
        {
            if (_initTried) return;
            _initTried = true;
            try
            {
                var path = cfg["Firebase:ServiceAccountPath"];
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    log.LogInformation("Firebase push: service-account file not found ({Path}) — push disabled.", path);
                    return;
                }
                var app = FirebaseApp.DefaultInstance ?? FirebaseApp.Create(new AppOptions
                {
                    Credential = GoogleCredential.FromFile(path),
                    ProjectId = cfg["Firebase:ProjectId"],
                });
                _messaging = FirebaseMessaging.GetMessaging(app);
                log.LogInformation("Firebase push: initialized for project {Project}.", cfg["Firebase:ProjectId"]);
            }
            catch (Exception ex) { log.LogError(ex, "Firebase push: initialization failed — push disabled."); }
        }
    }

    public async Task<int> PushToUserAsync(long userId, string title, string body, string? link, CancellationToken ct = default)
    {
        if (_messaging is null) return 0;
        var tokens = await _db.Set<DeviceToken>().Where(t => t.UserId == userId).ToListAsync(ct);
        if (tokens.Count == 0) return 0;

        // Deep link → absolute URL the service worker opens on click; falls back to the app home.
        // Stored links look like "#projects/6"; keep the hash so the SPA router picks them up.
        var url = string.IsNullOrWhiteSpace(link) ? _appUrl
            : link!.StartsWith("http") ? link
            : link.StartsWith("#") ? _appUrl + link
            : _appUrl + "#" + link;

        var sent = 0;
        var dead = new List<DeviceToken>();
        foreach (var t in tokens)
        {
            var msg = new Message
            {
                Token = t.Token,
                // "data" (not "notification") so our service worker fully controls rendering + click → deep link.
                Data = new Dictionary<string, string> { ["title"] = title, ["body"] = body, ["url"] = url },
                Webpush = new WebpushConfig
                {
                    Headers = new Dictionary<string, string> { ["Urgency"] = "high" },
                    FcmOptions = new WebpushFcmOptions { Link = url },
                },
                // Mobile App M5: the same DeviceTokens table now holds PHONE tokens too.
                // iOS needs an APNs alert payload for a banner when the app is backgrounded
                // (the data-only web shape renders nothing there); the data dict above still
                // carries the deep link the app routes on tap. Harmless for web tokens.
                Apns = new ApnsConfig
                {
                    Aps = new Aps
                    {
                        Alert = new ApsAlert { Title = title, Body = body },
                        Sound = "default",
                        ContentAvailable = true,
                    },
                },
                Android = new AndroidConfig { Priority = Priority.High },
            };
            try { await _messaging.SendAsync(msg, ct); sent++; t.LastSeenUtc = DateTime.UtcNow; }
            catch (FirebaseMessagingException fex)
            {
                // Token no longer valid (permission revoked / browser cleared) → prune it.
                if (fex.MessagingErrorCode is MessagingErrorCode.Unregistered or MessagingErrorCode.InvalidArgument)
                    dead.Add(t);
                else _log.LogWarning("Push to token failed ({Code}): {Msg}", fex.MessagingErrorCode, fex.Message);
            }
            catch (Exception ex) { _log.LogWarning(ex, "Push to a token failed."); }
        }
        if (dead.Count > 0) _db.Set<DeviceToken>().RemoveRange(dead);
        if (sent > 0 || dead.Count > 0) await _db.SaveChangesAsync(ct);
        return sent;
    }
}

/// <summary>
/// Background pusher — mirrors the notification emailer. Any notification that is email-eligible (same policy
/// the user chose) and not yet pushed gets a web push, provided the recipient has device tokens, push is
/// enabled on the company profile, and the server is configured. Runs every 30 seconds.
/// </summary>
public sealed class NotificationPushHostedService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<NotificationPushHostedService> _log;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    public NotificationPushHostedService(IServiceProvider sp, ILogger<NotificationPushHostedService> log) { _sp = sp; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch { return; } // let startup finish
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _sp.CreateScope();
                var sender = scope.ServiceProvider.GetRequiredService<IPushSender>();
                if (sender.Configured)
                {
                    var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
                    var enabled = await db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).Select(x => x.PushEnabled).FirstOrDefaultAsync(stoppingToken);
                    if (enabled)
                    {
                        var cutoff = DateTime.UtcNow.AddDays(-1); // don't push a stale backlog if enabled later
                        var pending = await db.Set<Notification>()
                            .Where(n => n.PushedAtUtc == null && n.EmailEligible && n.CreatedAtUtc >= cutoff
                                     && db.Set<DeviceToken>().Any(t => t.UserId == n.UserId))
                            .OrderBy(n => n.Id).Take(50).ToListAsync(stoppingToken);

                        // Per-user push preferences (mute by category / quiet hours). Absent row = permissive
                        // defaults. Quiet hours are evaluated in the display zone (Kuwait).
                        var uids = pending.Select(n => n.UserId).Distinct().ToList();
                        var prefs = await db.Set<NotificationPreference>().AsNoTracking()
                            .Where(p => uids.Contains(p.UserId))
                            .ToDictionaryAsync(p => p.UserId, stoppingToken);
                        var localNow = AppTime.Local(DateTime.UtcNow);

                        var n2 = 0;
                        foreach (var n in pending)
                        {
                            prefs.TryGetValue(n.UserId, out var pref);
                            var category = NotificationCategories.Of(n.Link, n.Type.ToString());
                            var decision = NotificationDelivery.Decide(pref, category, localNow);
                            // Quiet hours: leave it unpushed so a later pass delivers it once the window ends.
                            if (decision == PushDecision.DeferQuiet) continue;
                            // Send delivers; Suppress (push off / muted category) skips FCM but is still marked
                            // handled — the in-app bell already has it; muting only silences the phone.
                            // A failed send is ALSO marked handled: without that, one row that keeps throwing
                            // (e.g. a token pruned by a concurrent revoke mid-save) aborts the pass before the
                            // marks persist, and every already-delivered push re-sends each 30s — a spam loop.
                            // The bell keeps the notification either way.
                            if (decision == PushDecision.Send)
                            {
                                try { await sender.PushToUserAsync(n.UserId, n.Title, n.Body, n.Link, stoppingToken); }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                { _log.LogWarning(ex, "Push for notification {Id} failed — marked handled.", n.Id); }
                            }
                            n.PushedAtUtc = DateTime.UtcNow; n2++;
                        }
                        if (n2 > 0) { await db.SaveChangesAsync(stoppingToken); _log.LogInformation("Notification push: dispatched/suppressed {Count}.", n2); }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Notification push pass failed."); }
            try { await Task.Delay(Interval, stoppingToken); } catch { break; }
        }
    }
}
