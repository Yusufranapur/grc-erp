using System.Text;
using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;

namespace GRC.Web.Services;

/// <summary>
/// Thin client for the UPayments (Kuwait) hosted-checkout API. Two calls only:
///  - CreateLinkAsync  → POST /charge — returns the hosted payment link we hand to the client. When
///    multivendor is configured, the charge carries extraMerchantData so the GATEWAY itself splits the
///    settlement (partner commission → main merchant, remainder → the company IBAN). No manual transfers.
///  - GetStatusAsync   → GET /get-payment-status/{trackId} — the ONLY source of truth for "paid".
///    Webhooks and return-URLs merely trigger this server-to-server check; they are never trusted alone.
/// Field shapes vary slightly across UPayments versions, so responses are parsed defensively
/// (recursive property search) rather than bound to a rigid DTO.
/// </summary>
public interface IUPaymentsGateway
{
    Task<UpayLinkResult> CreateLinkAsync(CompanyProfile cfg, Invoice invoice, decimal amount, string linkNo, string publicBaseUrl, CancellationToken ct = default);
    Task<UpayStatusResult> GetStatusAsync(CompanyProfile cfg, string trackId, CancellationToken ct = default);
}

public sealed record UpayLinkResult(bool Ok, string? Error, string? Url = null, string? TrackId = null, string? Raw = null);
public sealed record UpayStatusResult(bool Ok, string? Error, bool Captured = false, string? ResultText = null, string? GatewayPaymentId = null, string? Raw = null);

public sealed class UPaymentsGateway : IUPaymentsGateway
{
    public const string DefaultSandboxBaseUrl = "https://sandboxapi.upayments.com/api/v1";

    private readonly IHttpClientFactory _http;
    private readonly ISecretCipher _cipher;
    public UPaymentsGateway(IHttpClientFactory http, ISecretCipher cipher) { _http = http; _cipher = cipher; }

    // Defense-in-depth (pentest F1): only ever talk to an official UPayments HTTPS host, even if the stored
    // base URL was tampered directly in the DB. A bad value falls back to the sandbox rather than leaking the
    // token to an attacker-controlled server.
    private static readonly string[] AllowedHosts = { "uapi.upayments.com", "api.upayments.com", "sandboxapi.upayments.com" };
    private static bool IsAllowed(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && AllowedHosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase);

    private HttpClient Client(CompanyProfile cfg, out string baseUrl)
    {
        baseUrl = IsAllowed(cfg.UpayBaseUrl) ? cfg.UpayBaseUrl!.TrimEnd('/') : DefaultSandboxBaseUrl;
        var c = _http.CreateClient("upayments");
        c.Timeout = TimeSpan.FromSeconds(40);
        var token = cfg.UpayApiToken ?? "";
        try { token = _cipher.Decrypt(token); } catch { /* stored plain (pre-encryption rows) — use as-is */ }
        c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    public async Task<UpayLinkResult> CreateLinkAsync(CompanyProfile cfg, Invoice invoice, decimal amount, string linkNo, string publicBaseUrl, CancellationToken ct = default)
    {
        var pub = publicBaseUrl.TrimEnd('/');
        var body = new Dictionary<string, object?>
        {
            ["products"] = new[] { new { name = $"Invoice {invoice.InvoiceNo}", description = $"Payment for invoice {invoice.InvoiceNo}", price = amount, quantity = 1 } },
            ["order"] = new { id = linkNo, reference = invoice.InvoiceNo, description = $"Invoice {invoice.InvoiceNo}", currency = "KWD", amount },
            ["reference"] = new { id = linkNo },
            ["customer"] = new
            {
                uniqueId = $"CLT-{invoice.ClientId}",
                name = Trunc(invoice.Client?.Name, 50),
                email = Trunc(invoice.Client?.Email, 50),
                mobile = Trunc(invoice.Client?.Mobile, 15),
            },
            ["language"] = "en",
            ["returnUrl"] = $"{pub}/pay-result.html?ref={linkNo}",
            ["cancelUrl"] = $"{pub}/pay-result.html?c=1&ref={linkNo}",
            ["notificationUrl"] = $"{pub}/api/v1/payment-links/webhook",
            ["tokens"] = new { },
        };
        // Multivendor split: the gateway settles our commission and deposits the remainder to the company IBAN.
        if (cfg.UpayMultivendor && !string.IsNullOrWhiteSpace(cfg.UpaySubMerchantIban))
            body["extraMerchantData"] = new[]
            {
                new
                {
                    amount,
                    knetCharge = cfg.UpayCommissionFixed, knetChargeType = "Fixed",
                    ccCharge = cfg.UpayCommissionFixed, ccChargeType = "Fixed",
                    ibanNumber = cfg.UpaySubMerchantIban!.Trim(),
                },
            };

        try
        {
            var http = Client(cfg, out var baseUrl);
            var resp = await http.PostAsync($"{baseUrl}/charge",
                new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return new UpayLinkResult(false, $"Gateway refused the request ({(int)resp.StatusCode}): {Trunc(FindString(raw, "message", "error") ?? raw, 300)}", Raw: raw);

            var url = FindString(raw, "link", "paymentLink", "payment_link", "url");
            var track = FindString(raw, "trackId", "track_id", "payment_id", "paymentId");
            if (string.IsNullOrWhiteSpace(url))
                return new UpayLinkResult(false, $"Gateway answered without a payment link: {Trunc(raw, 300)}", Raw: raw);
            // Some responses carry no track id — the hosted link itself embeds a session_id we can query
            // status with instead. Store it with a marker so GetStatusAsync knows which form to use.
            if (string.IsNullOrWhiteSpace(track))
            {
                var m = System.Text.RegularExpressions.Regex.Match(url, @"session_id=([0-9A-Za-z]+)");
                if (m.Success) track = "sid:" + m.Groups[1].Value;
            }
            return new UpayLinkResult(true, null, url, track, raw);
        }
        catch (Exception ex) { return new UpayLinkResult(false, $"Could not reach the payment gateway: {ex.Message}"); }
    }

    public async Task<UpayStatusResult> GetStatusAsync(CompanyProfile cfg, string trackId, CancellationToken ct = default)
    {
        try
        {
            var http = Client(cfg, out var baseUrl);
            // Two lookup forms: a real track id goes in the path; a "sid:" marker means query by session_id.
            var statusUrl = trackId.StartsWith("sid:", StringComparison.OrdinalIgnoreCase)
                ? $"{baseUrl}/get-payment-status?session_id={Uri.EscapeDataString(trackId[4..])}"
                : $"{baseUrl}/get-payment-status/{Uri.EscapeDataString(trackId)}";
            var resp = await http.GetAsync(statusUrl, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return new UpayStatusResult(false, $"Status check failed ({(int)resp.StatusCode}): {Trunc(FindString(raw, "message", "error") ?? raw, 300)}", Raw: raw);

            var result = FindString(raw, "result", "transactionStatus", "status");
            var gwPayId = FindString(raw, "payment_id", "paymentId");
            // "CAPTURED" = paid; "NOT CAPTURED" / "CANCELED" / anything else = not paid. Guard the substring trap.
            var captured = result is not null
                && result.Contains("CAPTURED", StringComparison.OrdinalIgnoreCase)
                && !result.Contains("NOT", StringComparison.OrdinalIgnoreCase);
            return new UpayStatusResult(true, null, captured, result, gwPayId, raw);
        }
        catch (Exception ex) { return new UpayStatusResult(false, $"Could not reach the payment gateway: {ex.Message}"); }
    }

    private static string? Trunc(string? s, int n) => s is null ? null : s.Length <= n ? s : s[..n];

    /// <summary>Depth-first search for the first non-empty string/number value under any of the given property names.</summary>
    private static string? FindString(string json, params string[] names)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Find(doc.RootElement, names);
        }
        catch { return null; }

        static string? Find(JsonElement el, string[] names)
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in el.EnumerateObject())
                    if (names.Any(n => string.Equals(n, p.Name, StringComparison.OrdinalIgnoreCase))
                        && p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number
                        && p.Value.ToString() is { Length: > 0 } v)
                        return v;
                foreach (var p in el.EnumerateObject())
                    if (Find(p.Value, names) is { } inner) return inner;
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray())
                    if (Find(item, names) is { } inner) return inner;
            }
            return null;
        }
    }
}
