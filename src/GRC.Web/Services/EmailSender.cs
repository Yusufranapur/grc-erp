using System.Net;
using System.Net.Mail;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GRC.Web.Services;

public sealed record EmailResult(bool Sent, string? Error);

/// <summary>Outbound email via SMTP. Reads SMTP settings from CompanyProfile each send and is a safe no-op
/// (Sent=false + reason, never throws) when email is disabled / unconfigured / the server is unreachable.</summary>
public interface IEmailSender
{
    Task<EmailResult> SendAsync(string? toEmail, string subject, string body, CancellationToken ct = default);
    /// <summary>Send a rich HTML email with a plain-text alternative (best deliverability). Same safe no-op semantics.</summary>
    Task<EmailResult> SendHtmlAsync(string? toEmail, string subject, string htmlBody, string? textBody, CancellationToken ct = default);
    /// <summary>BI R4: HTML email carrying one file attachment (scheduled report exports). Same safe no-op semantics.</summary>
    Task<EmailResult> SendHtmlWithAttachmentAsync(string? toEmail, string subject, string htmlBody, string? textBody,
        string attachmentName, byte[] attachmentBytes, string attachmentContentType, CancellationToken ct = default);
    Task<bool> IsConfiguredAsync(CancellationToken ct = default);
}

public sealed class SmtpEmailSender : IEmailSender
{
    private readonly IAppDbContext _db;
    private readonly ILogger<SmtpEmailSender> _log;
    private readonly ISecretCipher _cipher;
    public SmtpEmailSender(IAppDbContext db, ILogger<SmtpEmailSender> log, ISecretCipher cipher) { _db = db; _log = log; _cipher = cipher; }

    private Task<CompanyProfile?> CfgAsync(CancellationToken ct) =>
        _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    private static bool Ready(CompanyProfile? c) =>
        c is { SmtpEnabled: true } && !string.IsNullOrWhiteSpace(c.SmtpHost) && !string.IsNullOrWhiteSpace(c.SmtpFromEmail);

    public async Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Ready(await CfgAsync(ct));

    public Task<EmailResult> SendAsync(string? toEmail, string subject, string body, CancellationToken ct = default)
        => SendCoreAsync(toEmail, subject, plainBody: body, htmlBody: null, ct);

    public Task<EmailResult> SendHtmlAsync(string? toEmail, string subject, string htmlBody, string? textBody, CancellationToken ct = default)
        => SendCoreAsync(toEmail, subject, plainBody: textBody, htmlBody: htmlBody, ct);

    public Task<EmailResult> SendHtmlWithAttachmentAsync(string? toEmail, string subject, string htmlBody, string? textBody,
        string attachmentName, byte[] attachmentBytes, string attachmentContentType, CancellationToken ct = default)
        => SendCoreAsync(toEmail, subject, plainBody: textBody, htmlBody: htmlBody, ct, attachmentName, attachmentBytes, attachmentContentType);

    private async Task<EmailResult> SendCoreAsync(string? toEmail, string subject, string? plainBody, string? htmlBody, CancellationToken ct,
        string? attachmentName = null, byte[]? attachmentBytes = null, string? attachmentContentType = null)
    {
        if (string.IsNullOrWhiteSpace(toEmail)) return new EmailResult(false, "No recipient email address");
        var c = await CfgAsync(ct);
        if (!Ready(c)) return new EmailResult(false, "Email/SMTP is not configured or is disabled");
        try
        {
            using var msg = new MailMessage
            {
                From = new MailAddress(c!.SmtpFromEmail!, string.IsNullOrWhiteSpace(c.SmtpFromName) ? c.Name : c.SmtpFromName),
                Subject = subject,
            };
            msg.To.Add(toEmail);
            if (htmlBody is not null)
            {
                // Multipart alternative: text first (fallback for plain readers), then HTML (preferred).
                msg.Body = plainBody ?? StripHtml(htmlBody);
                msg.IsBodyHtml = false;
                msg.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(msg.Body, null, "text/plain"));
                msg.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html"));
            }
            else
            {
                msg.Body = plainBody ?? "";
                msg.IsBodyHtml = false;
            }
            using var attachmentStream = attachmentBytes is { Length: > 0 } ? new MemoryStream(attachmentBytes) : null;
            if (attachmentStream is not null)
                msg.Attachments.Add(new Attachment(attachmentStream, attachmentName ?? "report", attachmentContentType ?? "application/octet-stream"));
            using var client = new SmtpClient(c.SmtpHost, c.SmtpPort <= 0 ? 587 : c.SmtpPort) { EnableSsl = c.SmtpUseSsl, Timeout = 15000 };
            if (!string.IsNullOrWhiteSpace(c.SmtpUsername))
            {
                // Password is stored encrypted at rest — decrypt for the send. A legacy plaintext value passes
                // through unchanged; a null means an encrypted value couldn't be decrypted (fail clearly).
                var pw = _cipher.Decrypt(c.SmtpPassword);
                if (pw is null) return new EmailResult(false, "The stored email password could not be decrypted — re-enter it in Company & Branding.");
                client.Credentials = new NetworkCredential(c.SmtpUsername, pw);
            }
            await client.SendMailAsync(msg, ct);
            return new EmailResult(true, null);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Email send to {To} failed", toEmail);
            return new EmailResult(false, ex.Message);
        }
    }

    private static string StripHtml(string html) =>
        System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ").Replace("&nbsp;", " ").Trim();
}
