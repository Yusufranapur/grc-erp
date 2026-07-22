using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>Shared helpers for the centralized document engine: QR verify URL + approval-stamp lookup.</summary>
public static class DocumentSupport
{
    public static string F(decimal? d) => (d ?? 0).ToString("#,##0.000");

    public static string VerifyUrl(HttpRequest req, string type, long id, int rev)
        => $"{req.Scheme}://{req.Host}/api/v1/verify?type={type}&id={id}&rev={rev}";

    /// <summary>Bill-To address block, pulled live from the client master (name, address, contact, ref no).</summary>
    public static List<string> BillTo(Client? c)
    {
        var lines = new List<string>();
        if (c is null) return lines;
        if (!string.IsNullOrWhiteSpace(c.Name)) lines.Add(c.Name);
        if (!string.IsNullOrWhiteSpace(c.CompanyName) && c.CompanyName != c.Name) lines.Add(c.CompanyName!);
        if (!string.IsNullOrWhiteSpace(c.Address)) lines.Add(c.Address!);
        if (!string.IsNullOrWhiteSpace(c.ContactPerson)) lines.Add("Attn: " + c.ContactPerson);
        if (!string.IsNullOrWhiteSpace(c.Mobile)) lines.Add("Tel: " + c.Mobile);
        if (!string.IsNullOrWhiteSpace(c.Email)) lines.Add(c.Email!);
        if (!string.IsNullOrWhiteSpace(c.TaxNumber)) lines.Add("Tax No: " + c.TaxNumber);
        if (!string.IsNullOrWhiteSpace(c.ClientCode)) lines.Add("Client Ref: " + c.ClientCode);
        return lines;
    }

    /// <summary>Ship-To (delivery) block: a site/project name header followed by the full delivery address
    /// (multi-line supported). Duplicate lines are skipped so "Name / Name" can't happen.</summary>
    public static List<string> ShipTo(string? name, string? address)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(name)) lines.Add(name!.Trim());
        if (!string.IsNullOrWhiteSpace(address))
            foreach (var raw in address.Replace("\r\n", "\n").Split('\n'))
            {
                var t = raw.Trim();
                if (!string.IsNullOrWhiteSpace(t) && !lines.Contains(t)) lines.Add(t);
            }
        if (lines.Count == 0) lines.Add("As per project site");
        return lines;
    }

    /// <summary>Build the digital approval stamp from the approval engine's final Approve decision (null if none).</summary>
    public static async Task<ApprovalStamp?> StampAsync(IAppDbContext db, string docType, long id, CancellationToken ct)
    {
        var dec = await db.Set<ApprovalDecision>()
            .Include(d => d.Decider)
            .Include(d => d.ApprovalStep!).ThenInclude(s => s.ApproverRole)
            .Where(d => d.Action == ApprovalAction.Approve
                && d.ApprovalStep!.ApprovalRequest!.EntityType == docType
                && d.ApprovalStep!.ApprovalRequest!.EntityId == id)
            .OrderByDescending(d => d.DecidedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (dec is null) return null;
        return new ApprovalStamp
        {
            ApprovedBy = dec.Decider?.FullName ?? "—",
            Role = dec.ApprovalStep?.ApproverRole?.Name,
            Date = AppTime.FmtLong(dec.DecidedAtUtc),
            Level = "Level " + (dec.ApprovalStep?.StepNo ?? 1),
        };
    }
}
