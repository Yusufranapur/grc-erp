using System.Net;
using System.Text;

namespace GRC.Web.Services;

/// <summary>
/// Renders branded, email-client-safe HTML emails (table layout + inline CSS, ~600px, works in Outlook/Gmail/Apple Mail)
/// with a matching plain-text alternative. One entry point per email kind; all take the company name + brand colour so
/// mail matches the app. No external assets (images/fonts/CSS) — everything inline so nothing is blocked or broken.
/// </summary>
public static class EmailTemplates
{
    private const string DefaultBrand = "#3b4cb8";
    private static string Enc(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>Pick an accent + human status word from the notification title/body (works regardless of NotificationType).</summary>
    private static (string accent, string status) Classify(string title)
    {
        var t = (title ?? "").ToLowerInvariant();
        if (t.Contains("approved") || t.Contains("released") || t.Contains("received") && !t.Contains("needs")) return ("#16a34a", "Approved");
        if (t.Contains("rejected")) return ("#dc2626", "Rejected");
        if (t.Contains("returned")) return ("#d97706", "Returned");
        if (t.Contains("escalat") || t.Contains("overdue")) return ("#d97706", "Action overdue");
        if (t.Contains("approval") || t.Contains("needs your")) return (DefaultBrand, "Approval needed");
        return (DefaultBrand, "Notification");
    }

    /// <summary>Build the HTML + text for a workflow notification email.</summary>
    public static (string html, string text) BuildNotification(
        string companyName, string? brandHex, string appUrl, string? toName,
        string title, string message, string? link)
    {
        var (accent, status) = Classify(title);
        var brand = string.IsNullOrWhiteSpace(brandHex) ? DefaultBrand : brandHex!;  // header + CTA = company brand (consistent); pill = status accent
        var ctaUrl = BuildUrl(appUrl, link);
        var greeting = string.IsNullOrWhiteSpace(toName) ? "Hello," : $"Hi {Enc(toName!.Split(' ')[0])},";
        var footer =
            "You’re receiving this because email notifications are on for your account. " +
            "You can turn them off in the app under your profile (top-right menu → My profile).";

        var html = RenderHtml(companyName, brand, accent, status, greeting, title, message, ctaUrl, "Open in " + companyName, footer);
        var text = RenderText(companyName, title, message, ctaUrl, footer);
        return (html, text);
    }

    /// <summary>A simpler branded email used for the SMTP "test email" and other one-offs.</summary>
    public static (string html, string text) BuildSimple(
        string companyName, string? brandHex, string appUrl, string title, string message, string? ctaLabel = null)
    {
        var brand = string.IsNullOrWhiteSpace(brandHex) ? DefaultBrand : brandHex!;
        var html = RenderHtml(companyName, brand, brand, "", "Hello,", title, message,
            ctaLabel is null ? "" : appUrl, ctaLabel ?? "", "This is an automated message from " + companyName + ".");
        var text = RenderText(companyName, title, message, ctaLabel is null ? "" : appUrl, "This is an automated message from " + companyName + ".");
        return (html, text);
    }

    /// <summary>Password-reset email carrying the single-use secure link (already an absolute URL with the token).</summary>
    public static (string html, string text) BuildPasswordReset(
        string companyName, string? brandHex, string? toName, string resetUrl, int expiryMinutes)
    {
        var brand = string.IsNullOrWhiteSpace(brandHex) ? DefaultBrand : brandHex!;
        var greeting = string.IsNullOrWhiteSpace(toName) ? "Hello," : $"Hi {Enc(toName!.Split(' ')[0])},";
        const string title = "Reset your password";
        var message = $"We received a request to reset your password. Choose a new one using the button below. " +
                      $"This link is valid for {expiryMinutes} minutes and can be used only once.";
        const string footer = "If you didn’t request a password reset, you can safely ignore this email — your password " +
                              "won’t change. Never share this link with anyone.";
        var html = RenderHtml(companyName, brand, brand, "Password reset", greeting, title, message, resetUrl, "Reset my password", footer);
        var text = RenderText(companyName, title, message, resetUrl, footer);
        return (html, text);
    }

    /// <summary>Security confirmation that a password was just changed (also flags "if this wasn't you").</summary>
    public static (string html, string text) BuildPasswordChanged(
        string companyName, string? brandHex, string appUrl, string? toName)
    {
        var brand = string.IsNullOrWhiteSpace(brandHex) ? DefaultBrand : brandHex!;
        var greeting = string.IsNullOrWhiteSpace(toName) ? "Hello," : $"Hi {Enc(toName!.Split(' ')[0])},";
        const string title = "Your password was changed";
        const string message = "This confirms your account password was just changed. If this was you, no action is needed.";
        const string footer = "If you did NOT change your password, contact your administrator immediately — your account may be at risk.";
        var url = appUrl.TrimEnd('/') + "/";
        var html = RenderHtml(companyName, brand, brand, "Security", greeting, title, message, url, "Sign in", footer);
        var text = RenderText(companyName, title, message, url, footer);
        return (html, text);
    }

    /// <summary>Login verification code (OTP) email — the code is rendered LARGE inline (no link to click).</summary>
    public static (string html, string text) BuildLoginOtp(
        string companyName, string? brandHex, string? toName, string code, int expiryMinutes)
    {
        var brand = string.IsNullOrWhiteSpace(brandHex) ? DefaultBrand : brandHex!;
        var greeting = string.IsNullOrWhiteSpace(toName) ? "Dear User," : $"Hi {Enc(toName!.Split(' ')[0])},";
        const string title = "Your Login Verification Code";
        var message = $"Use this code to complete your sign-in. It is valid for {expiryMinutes} minutes and can be used only once.";
        const string footer = "If you did not attempt to log in, please contact your administrator immediately — someone may have your password.";

        // Same branded shell as the other emails, with a big code block instead of a CTA button.
        var co = Enc(companyName);
        var html = $@"<!DOCTYPE html><html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;padding:0;background:#f4f5f9;"">
  <span style=""display:none;max-height:0;overflow:hidden;opacity:0;"">{Enc(title)}: {Enc(code)}</span>
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f4f5f9;padding:28px 12px;"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:#ffffff;border-radius:14px;overflow:hidden;box-shadow:0 6px 24px rgba(31,42,103,.08);font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;"">
        <tr><td style=""background:{brand};padding:20px 32px;"">
          <span style=""color:#ffffff;font-size:20px;font-weight:800;letter-spacing:.2px;"">{co}</span>
          <span style=""color:#ffffff;opacity:.75;font-size:13px;font-weight:500;""> &nbsp;·&nbsp; G&amp;R Enterprise</span>
        </td></tr>
        <tr><td style=""padding:22px 32px 0 32px;"">
          <div style=""color:#111827;font-size:19px;font-weight:700;line-height:1.35;"">{Enc(title)}</div>
          <p style=""color:#4b5563;font-size:14px;line-height:1.6;margin:12px 0 0 0;"">{Enc(greeting)}</p>
          <p style=""color:#374151;font-size:15px;line-height:1.65;margin:8px 0 0 0;"">{Enc(message)}</p>
        </td></tr>
        <tr><td align=""center"" style=""padding:22px 32px 6px 32px;"">
          <div style=""display:inline-block;background:#f4f6fd;border:1px dashed {brand};border-radius:12px;padding:16px 34px;
                      font-size:34px;font-weight:800;letter-spacing:10px;color:{brand};font-family:Consolas,Menlo,monospace;"">{Enc(code)}</div>
          <p style=""color:#9aa1ad;font-size:12px;margin:10px 0 0 0;"">Valid for {expiryMinutes} minutes · single use</p>
        </td></tr>
        <tr><td style=""padding:20px 32px 0 32px;""><hr style=""border:none;border-top:1px solid #eceef3;margin:0;""></td></tr>
        <tr><td style=""padding:14px 32px 26px 32px;"">
          <p style=""color:#9aa1ad;font-size:12px;line-height:1.6;margin:0;"">{Enc(footer)}</p>
        </td></tr>
      </table>
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;"">
        <tr><td align=""center"" style=""padding:16px 8px;color:#b3b8c2;font-size:11px;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;"">
          &copy; {co} · This is an automated message — please do not reply.
        </td></tr>
      </table>
    </td></tr>
  </table>
</body></html>";
        var text = RenderText(companyName, title, $"{message}\n\nOTP: {code}\nValid For: {expiryMinutes} Minutes", "", footer);
        return (html, text);
    }

    /// <summary>Client-facing PAYMENT REQUEST: branded, bilingual (EN + AR), with an invoice summary card,
    /// a prominent amount-due block, the Pay-now CTA, accepted payment methods and a security note.
    /// This goes to CUSTOMERS (not staff), so no in-app links or notification-settings footer.</summary>
    public static (string html, string text) BuildPaymentRequest(
        string companyName, string? brandHex, string? clientName, string payUrl,
        string invoiceNo, DateTime invoiceDate, string? projectName,
        decimal invoiceTotal, decimal alreadyPaid, decimal amountDue,
        string? companyPhone, string? companyEmail)
    {
        var brand = string.IsNullOrWhiteSpace(brandHex) ? DefaultBrand : brandHex!;
        var co = Enc(companyName);
        var greet = string.IsNullOrWhiteSpace(clientName) ? "Dear Customer," : $"Dear {Enc(clientName)},";
        string Money(decimal v) => v.ToString("0.000") + " KD";
        var rowStyle = @"padding:7px 0;border-bottom:1px solid #eef0f5;color:#4b5563;font-size:13.5px;";
        var valStyle = @"padding:7px 0;border-bottom:1px solid #eef0f5;color:#111827;font-size:13.5px;font-weight:600;text-align:right;";
        var projRow = string.IsNullOrWhiteSpace(projectName) ? "" :
            $@"<tr><td style=""{rowStyle}"">Project / المشروع</td><td style=""{valStyle}"">{Enc(projectName)}</td></tr>";
        var paidRow = alreadyPaid <= 0 ? "" :
            $@"<tr><td style=""{rowStyle}"">Paid to date / المدفوع سابقًا</td><td style=""{valStyle}"">{Money(alreadyPaid)}</td></tr>";
        var contact = string.Join(" &nbsp;·&nbsp; ", new[]
        {
            string.IsNullOrWhiteSpace(companyPhone) ? null : $@"<span style=""white-space:nowrap;"">&#9742; {Enc(companyPhone)}</span>",
            string.IsNullOrWhiteSpace(companyEmail) ? null : $@"<a href=""mailto:{Enc(companyEmail)}"" style=""color:#6b7280;text-decoration:none;"">&#9993; {Enc(companyEmail)}</a>",
        }.Where(x => x != null));

        var html = $@"<!DOCTYPE html><html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;padding:0;background:#f4f5f9;"">
  <span style=""display:none;max-height:0;overflow:hidden;opacity:0;"">Payment request: {Money(amountDue)} for invoice {Enc(invoiceNo)}</span>
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f4f5f9;padding:28px 12px;"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:#ffffff;border-radius:14px;overflow:hidden;box-shadow:0 6px 24px rgba(31,42,103,.08);font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;"">

        <tr><td style=""background:{brand};padding:22px 32px;"">
          <span style=""color:#ffffff;font-size:20px;font-weight:800;letter-spacing:.2px;"">{co}</span><br>
          <span style=""color:#ffffff;opacity:.8;font-size:12.5px;font-weight:500;"">Payment Request &nbsp;·&nbsp; طلب دفع</span>
        </td></tr>

        <tr><td style=""padding:24px 32px 0 32px;"">
          <p style=""color:#111827;font-size:15px;font-weight:600;margin:0;"">{greet}</p>
          <p style=""color:#4b5563;font-size:14px;line-height:1.65;margin:10px 0 0 0;"">
            {co} kindly requests the payment below for invoice <b>{Enc(invoiceNo)}</b>.
            You can pay securely online in under a minute — no account or registration needed.</p>
          <p dir=""rtl"" style=""color:#6b7280;font-size:13.5px;line-height:1.7;margin:8px 0 0 0;text-align:right;"">
            نرجو التكرم بسداد المبلغ الموضح أدناه للفاتورة <b>{Enc(invoiceNo)}</b> عبر رابط الدفع الآمن — لا حاجة لتسجيل أو حساب.</p>
        </td></tr>

        <tr><td style=""padding:20px 32px 0 32px;"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0""
                 style=""background:#f8f9fd;border:1px solid #e8ebf3;border-radius:12px;"">
            <tr><td style=""padding:16px 20px 6px 20px;"">
              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"">
                <tr><td style=""{rowStyle}"">Invoice / الفاتورة</td><td style=""{valStyle}"">{Enc(invoiceNo)}</td></tr>
                <tr><td style=""{rowStyle}"">Date / التاريخ</td><td style=""{valStyle}"">{invoiceDate:dd MMM yyyy}</td></tr>
                {projRow}
                <tr><td style=""{rowStyle}"">Invoice amount / قيمة الفاتورة</td><td style=""{valStyle}"">{Money(invoiceTotal)}</td></tr>
                {paidRow}
              </table>
            </td></tr>
            <tr><td style=""padding:10px 20px 16px 20px;"">
              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"">
                <tr>
                  <td style=""color:#374151;font-size:14px;font-weight:700;padding-top:4px;"">Amount due now<br>
                      <span style=""font-weight:500;color:#6b7280;font-size:12.5px;"">المبلغ المطلوب الآن</span></td>
                  <td align=""right"" style=""color:{brand};font-size:26px;font-weight:800;white-space:nowrap;"">{Money(amountDue)}</td>
                </tr>
              </table>
            </td></tr>
          </table>
        </td></tr>

        <tr><td align=""center"" style=""padding:24px 32px 4px 32px;"">
          <a href=""{Enc(payUrl)}"" target=""_blank""
             style=""display:inline-block;background:{brand};color:#ffffff;text-decoration:none;font-size:16px;font-weight:700;
                    padding:14px 44px;border-radius:10px;box-shadow:0 4px 14px rgba(46,123,246,.35);"">
            Pay now &nbsp;·&nbsp; ادفع الآن &rarr;</a>
          <p style=""color:#9aa1ad;font-size:12px;margin:12px 0 0 0;"">
            KNET &nbsp;·&nbsp; Visa &nbsp;·&nbsp; Mastercard</p>
        </td></tr>

        <tr><td align=""center"" style=""padding:14px 32px 0 32px;"">
          <p style=""color:#8b93a1;font-size:12px;line-height:1.6;margin:0;max-width:440px;"">
            &#128274; Payments are processed on a secure page hosted by <b>UPayments</b>, a licensed Kuwaiti payment
            gateway. {co} never sees or stores your card details. A receipt is issued automatically once the
            payment completes.</p>
        </td></tr>

        <tr><td style=""padding:22px 32px 0 32px;""><hr style=""border:none;border-top:1px solid #eceef3;margin:0;""></td></tr>
        <tr><td align=""center"" style=""padding:14px 32px 24px 32px;"">
          <p style=""color:#6b7280;font-size:12.5px;line-height:1.7;margin:0;"">
            Questions about this invoice? We're happy to help. &nbsp;·&nbsp; لأي استفسار عن الفاتورة يسعدنا تواصلكم<br>
            {contact}</p>
        </td></tr>
      </table>
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;"">
        <tr><td align=""center"" style=""padding:16px 8px;color:#b3b8c2;font-size:11px;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;"">
          &copy; {co} · If you were not expecting this request, please ignore this email — no payment will be taken.
        </td></tr>
      </table>
    </td></tr>
  </table>
</body></html>";

        var text = $"{companyName} — Payment request\n\n" +
                   $"Invoice: {invoiceNo}\nDate: {invoiceDate:dd MMM yyyy}\n" +
                   (string.IsNullOrWhiteSpace(projectName) ? "" : $"Project: {projectName}\n") +
                   $"Invoice amount: {Money(invoiceTotal)}\n" +
                   (alreadyPaid > 0 ? $"Paid to date: {Money(alreadyPaid)}\n" : "") +
                   $"AMOUNT DUE NOW: {Money(amountDue)}\n\n" +
                   $"Pay securely online (KNET / Visa / Mastercard):\n{payUrl}\n\n" +
                   "Payments are processed by UPayments, a licensed Kuwaiti payment gateway. " +
                   "A receipt is issued automatically once the payment completes.\n\n" +
                   (string.IsNullOrWhiteSpace(companyPhone) ? "" : $"Phone: {companyPhone}\n") +
                   (string.IsNullOrWhiteSpace(companyEmail) ? "" : $"Email: {companyEmail}\n");
        return (html, text);
    }

    private static string BuildUrl(string appUrl, string? link)
    {
        var b = appUrl.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(link)) return b + "/";
        return link.StartsWith('#') ? $"{b}/{link}" : $"{b}/#{link.TrimStart('#')}";
    }

    private static string RenderHtml(string companyName, string brand, string accent, string status,
        string greeting, string title, string message, string ctaUrl, string ctaLabel, string footer)
    {
        var co = Enc(companyName);
        var pill = string.IsNullOrEmpty(status) ? "" :
            $@"<tr><td style=""padding:0 32px 4px 32px;"">
                 <span style=""display:inline-block;background:{accent}1a;color:{accent};font-size:12px;font-weight:700;
                        letter-spacing:.3px;text-transform:uppercase;padding:5px 11px;border-radius:20px;"">{Enc(status)}</span>
               </td></tr>";
        var cta = string.IsNullOrEmpty(ctaUrl) || string.IsNullOrEmpty(ctaLabel) ? "" :
            $@"<tr><td style=""padding:22px 32px 4px 32px;"">
                 <a href=""{Enc(ctaUrl)}"" target=""_blank"" style=""display:inline-block;background:{brand};color:#ffffff;
                    text-decoration:none;font-size:14px;font-weight:600;padding:12px 26px;border-radius:8px;"">{Enc(ctaLabel)} &rarr;</a>
               </td></tr>";

        var sb = new StringBuilder();
        sb.Append($@"<!DOCTYPE html><html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;padding:0;background:#f4f5f9;"">
  <span style=""display:none;max-height:0;overflow:hidden;opacity:0;"">{Enc(title)}</span>
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f4f5f9;padding:28px 12px;"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:#ffffff;border-radius:14px;overflow:hidden;box-shadow:0 6px 24px rgba(31,42,103,.08);font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;"">
        <tr><td style=""background:{brand};padding:20px 32px;"">
          <span style=""color:#ffffff;font-size:20px;font-weight:800;letter-spacing:.2px;"">{co}</span>
          <span style=""color:#ffffff;opacity:.75;font-size:13px;font-weight:500;""> &nbsp;·&nbsp; G&amp;R Enterprise</span>
        </td></tr>
        <tr><td style=""height:8px;""></td></tr>
        {pill}
        <tr><td style=""padding:8px 32px 0 32px;"">
          <div style=""color:#111827;font-size:19px;font-weight:700;line-height:1.35;"">{Enc(title)}</div>
        </td></tr>
        <tr><td style=""padding:6px 32px 0 32px;"">
          <p style=""color:#4b5563;font-size:14px;line-height:1.6;margin:10px 0 0 0;"">{Enc(greeting)}</p>
          <p style=""color:#374151;font-size:15px;line-height:1.65;margin:8px 0 0 0;"">{Enc(message)}</p>
        </td></tr>
        {cta}
        <tr><td style=""padding:26px 32px 0 32px;""><hr style=""border:none;border-top:1px solid #eceef3;margin:0;""></td></tr>
        <tr><td style=""padding:14px 32px 26px 32px;"">
          <p style=""color:#9aa1ad;font-size:12px;line-height:1.6;margin:0;"">{Enc(footer)}</p>
        </td></tr>
      </table>
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;"">
        <tr><td align=""center"" style=""padding:16px 8px;color:#b3b8c2;font-size:11px;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;"">
          &copy; {co} · This is an automated message — please do not reply.
        </td></tr>
      </table>
    </td></tr>
  </table>
</body></html>");
        return sb.ToString();
    }

    private static string RenderText(string companyName, string title, string message, string ctaUrl, string footer)
    {
        var sb = new StringBuilder();
        sb.AppendLine(companyName + " — G&R Enterprise");
        sb.AppendLine(new string('=', Math.Min(48, companyName.Length + 20)));
        sb.AppendLine();
        sb.AppendLine(title);
        sb.AppendLine();
        sb.AppendLine(message);
        if (!string.IsNullOrEmpty(ctaUrl)) { sb.AppendLine(); sb.AppendLine("Open: " + ctaUrl); }
        sb.AppendLine();
        sb.AppendLine("—");
        sb.AppendLine(footer);
        return sb.ToString();
    }
}
