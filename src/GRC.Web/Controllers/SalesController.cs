using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Inquiries ─────────────────────────
[ApiController]
[Route("api/v1/inquiries")]
public class InquiriesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ISalesScope _scope;
    public InquiriesController(IAppDbContext db, INumberGenerator numbers, ISalesScope scope) { _db = db; _numbers = numbers; _scope = scope; }

    public record InquiryDto(long Id, string InquiryNo, long ClientId, string? ClientName, string? ClientRefNo, string ProjectName,
        string? Location, string? SiteAddress, DateTime InquiryDate, long? AssignedPmId, string? AssignedPmName,
        long? AssignedSiteEngineerId, string? AssignedSiteEngineerName, InquiryStatus Status);
    public record InquiryInput(long ClientId, string ProjectName, string? Location, string? SiteAddress, DateTime InquiryDate,
        long? AssignedPmId, long? AssignedSiteEngineerId, InquiryStatus Status);

    private IQueryable<Inquiry> Q() => _db.Set<Inquiry>().Include(i => i.Client).Include(i => i.AssignedPm).Include(i => i.AssignedSiteEngineer);
    private static InquiryDto Map(Inquiry i) => new(i.Id, i.InquiryNo, i.ClientId, i.Client?.Name, i.Client?.ClientCode, i.ProjectName, i.Location, i.SiteAddress,
        i.InquiryDate, i.AssignedPmId, i.AssignedPm?.FullName, i.AssignedSiteEngineerId, i.AssignedSiteEngineer?.FullName, i.Status);

    [HttpGet, HasPermission("Inquiries.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] long? clientId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (clientId.HasValue) query = query.Where(i => i.ClientId == clientId);
        if (createdById.HasValue) query = query.Where(i => i.CreatedById == createdById);
        if (from.HasValue) query = query.Where(i => i.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(i => i.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var vis = await _scope.VisibleInquiryIdsAsync(ct); query = query.Where(i => vis.Contains(i.Id)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(i => i.InquiryNo.Contains(q) || i.ProjectName.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(i => i.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpPost, HasPermission("Inquiries.Create")]
    public async Task<IActionResult> Create([FromBody] InquiryInput input, CancellationToken ct)
    {
        if (!await _db.Set<Client>().AnyAsync(c => c.Id == input.ClientId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid client" });
        var i = new Inquiry
        {
            InquiryNo = await _numbers.NextAsync("INQUIRY", null, ct),
            ClientId = input.ClientId, ProjectName = input.ProjectName.Trim(), Location = input.Location?.Trim(), SiteAddress = input.SiteAddress?.Trim(),
            InquiryDate = input.InquiryDate == default ? DateTime.UtcNow : input.InquiryDate,
            AssignedPmId = input.AssignedPmId, AssignedSiteEngineerId = input.AssignedSiteEngineerId, Status = input.Status,
        };
        _db.Set<Inquiry>().Add(i);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == i.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Inquiries.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] InquiryInput input, CancellationToken ct)
    {
        var i = await _db.Set<Inquiry>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        if (!await _scope.CanSeeInquiryAsync(id, ct)) return NotFound();
        i.ClientId = input.ClientId; i.ProjectName = input.ProjectName.Trim(); i.Location = input.Location?.Trim(); i.SiteAddress = input.SiteAddress?.Trim();
        i.InquiryDate = input.InquiryDate; i.AssignedPmId = input.AssignedPmId; i.AssignedSiteEngineerId = input.AssignedSiteEngineerId; i.Status = input.Status;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Inquiries.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var i = await _db.Set<Inquiry>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        if (!await _scope.CanSeeInquiryAsync(id, ct)) return NotFound();
        _db.Set<Inquiry>().Remove(i);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

// ───────────────────────── Site Surveys ─────────────────────────
[ApiController]
[Route("api/v1/site-surveys")]
public class SiteSurveysController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly ISalesScope _scope;
    public SiteSurveysController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, ISalesScope scope) { _db = db; _numbers = numbers; _current = current; _scope = scope; }

    /// <summary>Owner-visible when the caller created the survey OR its inquiry is visible to them.</summary>
    private async Task<bool> CanSeeAsync(SiteSurvey s, CancellationToken ct)
        => _scope.IsAdmin || s.CreatedById == (_current.UserId ?? 0) || (await _scope.VisibleInquiryIdsAsync(ct)).Contains(s.InquiryId);

    public record ChecklistDto(long Id, string Section, string Item, string Answer, string? Note, int SortOrder);
    public record ChecklistInput(string Section, string Item, string? Answer, string? Note);
    public record MeasurementDto(long Id, string Description, decimal? Length, decimal? Width, decimal? Height, decimal Quantity, string? Unit, string? Remarks, int SortOrder);
    public record MeasurementInput(string Description, decimal? Length, decimal? Width, decimal? Height, decimal Quantity, string? Unit, string? Remarks);
    public record SurveyDto(long Id, string SurveyNo, long InquiryId, string? InquiryName, DateTime SurveyDate, string Status,
        string? Weather, string? SiteAccessNotes, string? Participants, string? ClientRepName, double? GpsLat, double? GpsLng,
        DateTime? CompletedAtUtc, bool Signed, string? Measurements, string? Notes,
        List<ChecklistDto> Checklist, List<MeasurementDto> MeasurementLines, int OpenIssues,
        double? SiteLat, double? SiteLng, string? SiteAddress, string? BoundaryJson,
        string? ParticipantIds, List<string> ParticipantNames);
    public record SurveyInput(long InquiryId, DateTime SurveyDate, string? Weather, string? SiteAccessNotes, string? Participants,
        string? ClientRepName, string? Measurements, string? Notes,
        List<ChecklistInput>? Checklist = null, List<MeasurementInput>? MeasurementLines = null,
        double? SiteLat = null, double? SiteLng = null, string? SiteAddress = null, string? BoundaryJson = null,
        string? ParticipantIds = null);
    public record CompleteInput(string? SurveyorSignature, string? ClientSignature, string? ClientRepName, double? GpsLat, double? GpsLng);

    // Industry-standard pre-start checklist (SafetyCulture pre-start template pattern) seeded on every new survey.
    private static readonly (string Section, string Item)[] DefaultChecklist =
    {
        ("Access & Logistics", "Site access suitable for delivery vehicles"),
        ("Access & Logistics", "Space available for material storage / offloading"),
        ("Access & Logistics", "Working-hours or noise restrictions apply"),
        ("Utilities", "Electrical power available on site"),
        ("Utilities", "Water supply available on site"),
        ("Utilities", "Drainage / sewer connection identified"),
        ("Existing Conditions", "Existing structures to demolish or protect"),
        ("Existing Conditions", "Ground conditions suitable for planned works"),
        ("Existing Conditions", "Evidence of asbestos / hazardous materials"),
        ("Safety & Surroundings", "Overhead power lines or obstructions present"),
        ("Safety & Surroundings", "Neighbouring buildings / shared walls at risk"),
        ("Safety & Surroundings", "Public interface — pedestrian protection needed"),
        ("Requirements", "Scaffolding required"),
        ("Requirements", "Crane / lifting equipment required"),
        ("Requirements", "Space for site office / welfare facilities"),
    };

    private IQueryable<SiteSurvey> Q() => _db.Set<SiteSurvey>().Include(s => s.Inquiry).Include(s => s.Checklist).Include(s => s.MeasurementLines);
    private static SurveyDto Map(SiteSurvey s, Dictionary<long, string>? userNames = null) => new(s.Id, s.SurveyNo, s.InquiryId,
        s.Inquiry == null ? null : s.Inquiry.InquiryNo + " · " + s.Inquiry.ProjectName, s.SurveyDate, s.Status.ToString(),
        s.Weather, s.SiteAccessNotes, s.Participants, s.ClientRepName, s.GpsLat, s.GpsLng,
        s.CompletedAtUtc, !string.IsNullOrEmpty(s.SurveyorSignature), s.Measurements, s.Notes,
        s.Checklist.OrderBy(c => c.SortOrder).Select(c => new ChecklistDto(c.Id, c.Section, c.Item, c.Answer.ToString(), c.Note, c.SortOrder)).ToList(),
        s.MeasurementLines.OrderBy(m => m.SortOrder).Select(m => new MeasurementDto(m.Id, m.Description, m.Length, m.Width, m.Height, m.Quantity, m.Unit, m.Remarks, m.SortOrder)).ToList(),
        // "Open issues" = checklist answers flagged the risky way (No on availability items reads as an issue is
        // domain-dependent, so we simply count items answered "No" — surveyors phrase questions so "No" is the flag).
        s.Checklist.Count(c => c.Answer == SurveyAnswer.No),
        s.SiteLat, s.SiteLng, s.SiteAddress, s.BoundaryJson,
        s.ParticipantIds, ResolveNames(s.ParticipantIds, userNames));

    // Attendee ids → live user names (a renamed employee shows correctly everywhere, incl. old surveys).
    private static List<string> ResolveNames(string? csv, Dictionary<long, string>? names)
    {
        if (string.IsNullOrWhiteSpace(csv) || names is null) return new();
        return csv.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => long.TryParse(x.Trim(), out var id) && names.TryGetValue(id, out var n) ? n : null)
            .Where(n => n != null).Select(n => n!).ToList();
    }
    private async Task<Dictionary<long, string>> UserNamesAsync(CancellationToken ct) =>
        await _db.Set<User>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

    private static SurveyAnswer ParseAnswer(string? a) => Enum.TryParse<SurveyAnswer>(a, true, out var v) ? v : SurveyAnswer.Unanswered;

    private static decimal DeriveQty(decimal? l, decimal? w, decimal? h)
    {
        var dims = new[] { l, w, h }.Where(d => d is > 0).Select(d => d!.Value).ToList();
        return dims.Count == 0 ? 0 : dims.Aggregate(1m, (a, b) => a * b);
    }

    // Replace the child collections. Removed rows are deleted THROUGH the context (RemoveRange) rather than by
    // clearing the nav — clearing severs a required FK and EF would try to null it (→ error), not delete.
    private void ApplyLines(SiteSurvey s, SurveyInput input)
    {
        if (input.Checklist is not null)
        {
            _db.Set<SurveyChecklistItem>().RemoveRange(s.Checklist);
            s.Checklist.Clear();
            var i = 0;
            foreach (var c in input.Checklist.Where(c => !string.IsNullOrWhiteSpace(c.Item)))
                s.Checklist.Add(new SurveyChecklistItem { Section = c.Section?.Trim() ?? "General", Item = c.Item.Trim(), Answer = ParseAnswer(c.Answer), Note = c.Note, SortOrder = i++ });
        }
        if (input.MeasurementLines is not null)
        {
            _db.Set<SurveyMeasurement>().RemoveRange(s.MeasurementLines);
            s.MeasurementLines.Clear();
            var i = 0;
            foreach (var m in input.MeasurementLines.Where(m => !string.IsNullOrWhiteSpace(m.Description)))
                s.MeasurementLines.Add(new SurveyMeasurement
                {
                    Description = m.Description.Trim(), Length = m.Length, Width = m.Width, Height = m.Height,
                    // Quantity: typed value wins; else derived from the dimensions (L×W×H → m³, L×W → m², L → m).
                    Quantity = m.Quantity > 0 ? m.Quantity : DeriveQty(m.Length, m.Width, m.Height),
                    Unit = m.Unit, Remarks = m.Remarks, SortOrder = i++,
                });
        }
    }

    [HttpGet, HasPermission("SiteSurveys.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] long? inquiryId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (inquiryId.HasValue) query = query.Where(s => s.InquiryId == inquiryId);
        if (createdById.HasValue) query = query.Where(s => s.CreatedById == createdById);
        if (from.HasValue) query = query.Where(s => s.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(s => s.CreatedAtUtc < to.Value.AddDays(1));
        if (!_scope.IsAdmin) { var uid = _current.UserId ?? 0; var vis = await _scope.VisibleInquiryIdsAsync(ct); query = query.Where(s => s.CreatedById == uid || vis.Contains(s.InquiryId)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(s => s.SurveyNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(s => s.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var names = await UserNamesAsync(ct);
        return Ok(new { data = rows.Select(s => Map(s, names)), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("SiteSurveys.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var s = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null || !await CanSeeAsync(s, ct)) return NotFound();
        return Ok(Map(s, await UserNamesAsync(ct)));
    }

    [HttpPost, HasPermission("SiteSurveys.Create")]
    public async Task<IActionResult> Create([FromBody] SurveyInput input, CancellationToken ct)
    {
        if (!await _db.Set<Inquiry>().AnyAsync(i => i.Id == input.InquiryId, ct)) return BadRequest(new ProblemDetails { Title = "Select a valid inquiry" });
        var s = new SiteSurvey
        {
            SurveyNo = await _numbers.NextAsync("SURVEY", null, ct),
            InquiryId = input.InquiryId, SurveyDate = input.SurveyDate == default ? DateTime.UtcNow : input.SurveyDate,
            Weather = input.Weather, SiteAccessNotes = input.SiteAccessNotes, Participants = input.Participants,
            ClientRepName = input.ClientRepName, Measurements = input.Measurements, Notes = input.Notes,
            SiteLat = input.SiteLat, SiteLng = input.SiteLng, SiteAddress = input.SiteAddress, BoundaryJson = input.BoundaryJson,
            ParticipantIds = input.ParticipantIds,
        };
        ApplyLines(s, input);
        // A fresh survey without its own checklist gets the standard pre-start template (edit/answer as you go).
        if (s.Checklist.Count == 0)
        {
            var i = 0;
            foreach (var (section, item) in DefaultChecklist)
                s.Checklist.Add(new SurveyChecklistItem { Section = section, Item = item, SortOrder = i++ });
        }
        _db.Set<SiteSurvey>().Add(s);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == s.Id, ct), await UserNamesAsync(ct)));
    }

    [HttpPut("{id:long}"), HasPermission("SiteSurveys.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] SurveyInput input, CancellationToken ct)
    {
        var s = await Q().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        if (!await CanSeeAsync(s, ct)) return NotFound();
        if (s.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "This survey is signed off and locked — an administrator can reopen it if a correction is needed." });
        s.InquiryId = input.InquiryId; s.SurveyDate = input.SurveyDate;
        s.Weather = input.Weather; s.SiteAccessNotes = input.SiteAccessNotes; s.Participants = input.Participants;
        s.ClientRepName = input.ClientRepName; s.Measurements = input.Measurements; s.Notes = input.Notes;
        s.SiteLat = input.SiteLat; s.SiteLng = input.SiteLng; s.SiteAddress = input.SiteAddress; s.BoundaryJson = input.BoundaryJson;
        s.ParticipantIds = input.ParticipantIds;
        ApplyLines(s, input);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct), await UserNamesAsync(ct)));
    }

    /// <summary>Sign off the survey on site: stores the surveyor's (and optionally the client rep's) signature
    /// plus the device GPS position, then locks the record. The PDF carries the signatures + GPS stamp.</summary>
    [HttpPost("{id:long}/complete"), HasPermission("SiteSurveys.Edit")]
    public async Task<IActionResult> Complete(long id, [FromBody] CompleteInput input, CancellationToken ct)
    {
        var s = await _db.Set<SiteSurvey>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        if (!await CanSeeAsync(s, ct)) return NotFound();
        if (s.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "This survey is already signed off." });
        if (string.IsNullOrWhiteSpace(input.SurveyorSignature))
            return BadRequest(new ProblemDetails { Title = "The surveyor's signature is required to sign off." });
        if (input.SurveyorSignature.Length > 200_000 || (input.ClientSignature?.Length ?? 0) > 200_000)
            return BadRequest(new ProblemDetails { Title = "Signature image is too large." });
        s.SurveyorSignature = input.SurveyorSignature;
        s.ClientSignature = string.IsNullOrWhiteSpace(input.ClientSignature) ? null : input.ClientSignature;
        if (!string.IsNullOrWhiteSpace(input.ClientRepName)) s.ClientRepName = input.ClientRepName.Trim();
        s.GpsLat = input.GpsLat; s.GpsLng = input.GpsLng;
        s.Status = DocumentStatus.Approved;
        s.CompletedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, completedAtUtc = s.CompletedAtUtc });
    }

    /// <summary>Admin: reopen a signed-off survey for correction (clears the lock, keeps the signatures until re-sign-off).</summary>
    [HttpPost("{id:long}/reopen"), HasPermission("SiteSurveys.Edit")]
    public async Task<IActionResult> Reopen(long id, CancellationToken ct)
    {
        if (!_scope.IsAdmin) return StatusCode(403, new ProblemDetails { Title = "Only an administrator can reopen a signed-off survey", Status = 403 });
        var s = await _db.Set<SiteSurvey>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        if (s.Status != DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "This survey isn't signed off." });
        s.Status = DocumentStatus.Draft;
        s.CompletedAtUtc = null;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>Branded Site Survey Report PDF: header facts + GPS, checklist by section, measurement table,
    /// notes, embedded photo evidence with captions, and the on-site signatures.</summary>
    [HttpGet("{id:long}/pdf"), HasPermission("SiteSurveys.Read")]
    public async Task<IActionResult> Pdf(long id, [FromQuery] string? copy, [FromServices] IDocumentEngine engine, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (DocumentAudience.Profiles[audience].InternalPermRequired && !DocumentAudience.CanInternal(User)) return Forbid();
        var s = await Q().AsNoTracking().Include(x => x.Inquiry!.Client).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null || !await CanSeeAsync(s, ct)) return NotFound();

        var meta = new List<KeyValuePair<string, string>>
        {
            new("Inquiry", s.Inquiry?.InquiryNo ?? ""), new("Client", s.Inquiry?.Client?.Name ?? ""),
            new("Site", s.Inquiry?.SiteAddress ?? s.Inquiry?.Location ?? ""),
            new("Survey date", AppTime.Fmt(s.SurveyDate, "dd-MMM-yyyy")), new("Status", s.Status == DocumentStatus.Approved ? "Signed off" : s.Status.ToString()),
        };
        if (!string.IsNullOrWhiteSpace(s.Weather)) meta.Add(new("Weather", s.Weather!));
        // Attended by = mapped employees (ids → live names) + any external attendees typed free-text.
        var attendees = ResolveNames(s.ParticipantIds, await UserNamesAsync(ct));
        if (!string.IsNullOrWhiteSpace(s.Participants)) attendees.Add(s.Participants!.Trim());
        if (attendees.Count > 0) meta.Add(new("Attended by", string.Join(", ", attendees)));
        if (!string.IsNullOrWhiteSpace(s.ClientRepName)) meta.Add(new("Client representative", s.ClientRepName!));
        if (!string.IsNullOrWhiteSpace(s.SiteAddress)) meta.Add(new("Site address", s.SiteAddress));
        if (s.SiteLat is not null && s.SiteLng is not null) meta.Add(new("Site location", $"{s.SiteLat:0.######}, {s.SiteLng:0.######}"));
        if (s.GpsLat is not null && s.GpsLng is not null) meta.Add(new("GPS", $"{s.GpsLat:0.######}, {s.GpsLng:0.######}"));

        static string Ans(SurveyAnswer a) => a switch { SurveyAnswer.Yes => "Yes", SurveyAnswer.No => "NO", SurveyAnswer.NotApplicable => "N/A", _ => "—" };
        var sections = s.Checklist.OrderBy(c => c.SortOrder).GroupBy(c => c.Section).Select(g => new DocSection
        {
            Caption = g.Key,
            Table = new DocTable
            {
                Columns = new() { new("Item", 4f), new("Answer", 1f), new("Note", 3f) },
                Rows = g.Select(c => new[] { c.Item, Ans(c.Answer), c.Note ?? "" }).ToList(),
            },
        }).ToList();
        if (s.MeasurementLines.Count > 0)
            sections.Add(new DocSection
            {
                Caption = "Measurements",
                Table = new DocTable
                {
                    Columns = new() { new("#", 0.5f), new("Element / location", 3.4f), new("L", 0.9f, true), new("W", 0.9f, true), new("H", 0.9f, true), new("Qty", 1f, true), new("Unit", 0.8f), new("Remarks", 2.4f) },
                    Rows = s.MeasurementLines.OrderBy(m => m.SortOrder).Select((m, i) => new[]
                    {
                        (i + 1).ToString(), m.Description, m.Length?.ToString("0.###") ?? "", m.Width?.ToString("0.###") ?? "",
                        m.Height?.ToString("0.###") ?? "", m.Quantity.ToString("0.###"), m.Unit ?? "", m.Remarks ?? "",
                    }).ToList(),
                },
            });

        var body = new List<string>();
        if (!string.IsNullOrWhiteSpace(s.SiteAccessNotes)) body.Add("Site access: " + s.SiteAccessNotes);
        if (!string.IsNullOrWhiteSpace(s.Notes)) body.Add("Notes: " + s.Notes);
        if (!string.IsNullOrWhiteSpace(s.Measurements)) body.Add("Notes (measurements): " + s.Measurements);

        // Photo evidence: image attachments on this survey (up to 12, oldest first = the surveyor's capture order).
        var photos = (await _db.Set<Document>().AsNoTracking()
                .Where(d => d.EntityType == "SiteSurvey" && d.EntityId == id && d.FileData != null && d.ContentType != null && d.ContentType.StartsWith("image/"))
                .OrderBy(d => d.Id).Take(12).Select(d => new { d.FileData, d.FileName, d.Category }).ToListAsync(ct))
            .Select(d => new DocPhoto(d.FileData!, string.IsNullOrWhiteSpace(d.Category) ? d.FileName : d.Category!)).ToList();

        var fieldSignatures = new List<DocFieldSignature>();
        if (SignatureBytes(s.SurveyorSignature) is { } sb) fieldSignatures.Add(new DocFieldSignature(sb, "Surveyor"));
        if (SignatureBytes(s.ClientSignature) is { } cb) fieldSignatures.Add(new DocFieldSignature(cb, "Client representative" + (string.IsNullOrWhiteSpace(s.ClientRepName) ? "" : " — " + s.ClientRepName)));

        var model = new DocumentModel
        {
            DocType = "Site Survey", Title = "SITE SURVEY REPORT", DocNo = s.SurveyNo, Revision = 1,
            Status = s.Status == DocumentStatus.Approved ? "Approved" : s.Status.ToString(),
            Meta = meta, Sections = sections, BodyParagraphs = body,
            Photos = photos, FieldSignatures = fieldSignatures,
            Signatories = new() { "Surveyed by", "Reviewed by" },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "SiteSurvey", id, 1),
        };
        await DocumentAudience.ApplyAsync(_db, model, audience, "SiteSurvey", id, s, ct);
        return File(engine.Render(model), "application/pdf", $"{s.SurveyNo}{DocumentAudience.Profiles[audience].FileSuffix}.pdf");
    }

    private static byte[]? SignatureBytes(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        var ix = dataUrl.IndexOf("base64,", StringComparison.Ordinal);
        try { return Convert.FromBase64String(ix >= 0 ? dataUrl[(ix + 7)..] : dataUrl); } catch { return null; }
    }

    [HttpDelete("{id:long}"), HasPermission("SiteSurveys.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var s = await _db.Set<SiteSurvey>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        if (!await CanSeeAsync(s, ct)) return NotFound();
        if (s.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "A signed-off survey cannot be deleted — an administrator can reopen it first if it truly must go." });
        _db.Set<SiteSurvey>().Remove(s);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
