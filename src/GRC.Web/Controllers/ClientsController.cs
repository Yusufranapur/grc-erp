using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// The Client master record — the CRM hub every inquiry, quotation, project, invoice, payment, document
/// and note hangs off (2026-07-13 enhancement). Beyond CRUD it serves the 360° overview, the activity
/// timeline, duplicate detection, and manual note logging. Reads/roll-ups are scoped for non-admins:
/// a scope miss returns NotFound (never Forbid), matching the rest of the app.
/// </summary>
[ApiController]
[Route("api/v1/clients")]
public class ClientsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IProjectScope _projectScope;
    private readonly ISalesScope _salesScope;
    public ClientsController(IAppDbContext db, INumberGenerator numbers, IProjectScope projectScope, ISalesScope salesScope)
    { _db = db; _numbers = numbers; _projectScope = projectScope; _salesScope = salesScope; }

    // ───────────────────────── DTOs ─────────────────────────

    public record ContactDto(long Id, string Name, string? Role, string? Designation, string? Email,
        string? Mobile, string? OfficePhone, bool IsPrimary, int SortOrder);
    public record ContactInput(string Name, string? Role, string? Designation, string? Email,
        string? Mobile, string? OfficePhone, bool IsPrimary, int SortOrder);

    public record ClientDto(
        long Id, string ClientCode, string Name, string? ShortName,
        int Type, int Relationship, int Status, bool IsActive,
        string? CompanyName, string? CommercialReg, string? TaxNumber, string? Industry, int? Size, string? Website,
        string? ContactPerson, string? Designation, string? Mobile, string? Email, string? OfficePhone,
        string? Country, string? City, string? Area, string? Address, string? AddressLine2, double? MapLat, double? MapLng,
        decimal CreditLimit, string? PaymentTerms, string? Currency, string? PaymentMethod,
        string? Category, string? Segment, string? LeadSource,
        IEnumerable<ContactDto> Contacts, string? RowVersion);

    public record ClientInput(
        string Name, string? ShortName, int Type, int Relationship, int Status, bool IsActive,
        string? CompanyName, string? CommercialReg, string? TaxNumber, string? Industry, int? Size, string? Website,
        string? ContactPerson, string? Designation, string? Mobile, string? Email, string? OfficePhone,
        string? Country, string? City, string? Area, string? Address, string? AddressLine2, double? MapLat, double? MapLng,
        decimal CreditLimit, string? PaymentTerms, string? Currency, string? PaymentMethod,
        string? Category, string? Segment, string? LeadSource,
        IEnumerable<ContactInput>? Contacts, string? RowVersion = null);

    private static ContactDto MapContact(ClientContact k) =>
        new(k.Id, k.Name, k.Role, k.Designation, k.Email, k.Mobile, k.OfficePhone, k.IsPrimary, k.SortOrder);

    private static ClientDto Map(Client c) => new(
        c.Id, c.ClientCode, c.Name, c.ShortName,
        (int)c.Type, (int)c.Relationship, (int)c.Status, c.IsActive,
        c.CompanyName, c.CommercialReg, c.TaxNumber, c.Industry, c.Size.HasValue ? (int)c.Size.Value : null, c.Website,
        c.ContactPerson, c.Designation, c.Mobile, c.Email, c.OfficePhone,
        c.Country, c.City, c.Area, c.Address, c.AddressLine2, c.MapLat, c.MapLng,
        c.CreditLimit, c.PaymentTerms, c.Currency, c.PaymentMethod,
        c.Category, c.Segment, c.LeadSource,
        (c.Contacts ?? new List<ClientContact>()).OrderBy(k => k.SortOrder).ThenBy(k => k.Id).Select(MapContact),
        Concurrency.Token(c));

    // IsActive is derived from Status so the two never drift (legacy filters read IsActive).
    private static bool ActiveFrom(ClientStatus s) => s is ClientStatus.Prospect or ClientStatus.Active;

    // ───────────────────────── List ─────────────────────────

    [HttpGet, HasPermission("Clients.Read")]
    public async Task<IActionResult> List([FromQuery] string? q,
        [FromQuery] bool? isActive, [FromQuery] int? type, [FromQuery] int? relationship, [FromQuery] int? status,
        [FromQuery] string? city, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = _db.Set<Client>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c =>
            c.Name.Contains(q) || c.ClientCode.Contains(q) || c.CompanyName!.Contains(q) ||
            c.ContactPerson!.Contains(q) || c.Mobile!.Contains(q) || c.City!.Contains(q));
        if (isActive.HasValue)     query = query.Where(c => c.IsActive == isActive);
        if (type.HasValue)         query = query.Where(c => (int)c.Type == type);
        if (relationship.HasValue) query = query.Where(c => (int)c.Relationship == relationship);
        if (status.HasValue)       query = query.Where(c => (int)c.Status == status);
        if (!string.IsNullOrWhiteSpace(city)) query = query.Where(c => c.City == city);
        if (createdById.HasValue)  query = query.Where(c => c.CreatedById == createdById);
        if (from.HasValue) query = query.Where(c => c.CreatedAtUtc >= from.Value);
        if (to.HasValue)   query = query.Where(c => c.CreatedAtUtc < to.Value.AddDays(1));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(c => c.Name).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new
            {
                c.Id, c.ClientCode, c.Name, c.CompanyName, c.ContactPerson, c.Mobile,
                type = (int)c.Type, relationship = (int)c.Relationship, status = (int)c.Status,
                c.City, c.IsActive,
            }).ToListAsync(ct);
        return Ok(new { data = rows, page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Clients.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var c = await _db.Set<Client>().AsNoTracking().Include(x => x.Contacts)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        return c is null ? NotFound() : Ok(Map(c));
    }

    // ───────────────────────── Duplicate detection ─────────────────────────

    /// <summary>Checks for likely-duplicate clients by name / mobile / email / CR before saving.
    /// Returns the matches (empty = clear to save). excludeId skips the record being edited.</summary>
    [HttpGet("check-duplicate"), HasPermission("Clients.Read")]
    public async Task<IActionResult> CheckDuplicate([FromQuery] string? name, [FromQuery] string? mobile,
        [FromQuery] string? email, [FromQuery] string? cr, [FromQuery] long? excludeId, CancellationToken ct)
    {
        name = name?.Trim(); mobile = mobile?.Trim(); email = email?.Trim(); cr = cr?.Trim();
        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(mobile) &&
            string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(cr))
            return Ok(new { matches = Array.Empty<object>() });

        var query = _db.Set<Client>().AsNoTracking();
        if (excludeId.HasValue) query = query.Where(c => c.Id != excludeId.Value);

        var candidates = await query.Where(c =>
            (name != null && name != "" && (c.Name == name || c.CompanyName == name)) ||
            (mobile != null && mobile != "" && c.Mobile == mobile) ||
            (email != null && email != "" && c.Email == email) ||
            (cr != null && cr != "" && c.CommercialReg == cr))
            .OrderBy(c => c.Name).Take(10)
            .Select(c => new { c.Id, c.ClientCode, c.Name, c.CompanyName, c.Mobile, c.Email, c.CommercialReg })
            .ToListAsync(ct);

        var matches = candidates.Select(c => new
        {
            c.Id, c.ClientCode, c.Name, c.CompanyName, c.Mobile,
            on = string.Join(", ", new[]
            {
                (!string.IsNullOrEmpty(name) && (c.Name == name || c.CompanyName == name)) ? "name" : null,
                (!string.IsNullOrEmpty(mobile) && c.Mobile == mobile) ? "mobile" : null,
                (!string.IsNullOrEmpty(email) && c.Email == email) ? "email" : null,
                (!string.IsNullOrEmpty(cr) && c.CommercialReg == cr) ? "CR" : null,
            }.Where(x => x != null)),
        });
        return Ok(new { matches });
    }

    // ───────────────────────── 360° overview ─────────────────────────

    /// <summary>360° client view — related records + roll-up financials (owner-scoped for non-admins).</summary>
    [HttpGet("{id:long}/overview"), HasPermission("Clients.Read")]
    public async Task<IActionResult> Overview(long id, CancellationToken ct)
    {
        var c = await _db.Set<Client>().AsNoTracking().Include(x => x.Contacts)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();

        var admin = _projectScope.IsAdmin;
        var visProjectIds = admin ? null : await _projectScope.VisibleProjectIdsAsync(ct);
        var visInquiryIds = admin ? null : await _salesScope.VisibleInquiryIdsAsync(ct);

        var inquiryQuery = _db.Set<Inquiry>().AsNoTracking().Where(i => i.ClientId == id);
        if (!admin) inquiryQuery = inquiryQuery.Where(i => visInquiryIds!.Contains(i.Id));
        var inquiries = await inquiryQuery
            .OrderByDescending(i => i.Id).Take(50)
            .Select(i => new { i.Id, i.InquiryNo, i.ProjectName, i.Location, status = (int)i.Status, i.InquiryDate }).ToListAsync(ct);

        var projectQuery = _db.Set<Project>().AsNoTracking().Where(p => p.ClientId == id);
        if (!admin) projectQuery = projectQuery.Where(p => visProjectIds!.Contains(p.Id));
        var projects = await projectQuery
            .OrderByDescending(p => p.Id).Take(50)
            .Select(p => new { p.Id, p.ProjectNo, p.Name, status = (int)p.Status, p.ContractValue, p.RevisedContractValue }).ToListAsync(ct);

        var quotationQuery = _db.Set<Quotation>().AsNoTracking().Where(qn => qn.ClientId == id);
        if (!admin) quotationQuery = quotationQuery.Where(qn => visInquiryIds!.Contains(qn.Boq!.InquiryId));
        var quotations = await quotationQuery
            .OrderByDescending(qn => qn.Id).Take(50)
            .Select(qn => new { qn.Id, qn.QuotationNo, qn.Revision, status = (int)qn.Status, qn.GrandTotal }).ToListAsync(ct);

        var contractValue = projects.Sum(p => p.RevisedContractValue == 0 ? p.ContractValue : p.RevisedContractValue);
        var invoiceQuery = _db.Set<Invoice>().AsNoTracking().Where(i => i.ClientId == id);
        if (!admin) invoiceQuery = invoiceQuery.Where(i => visProjectIds!.Contains(i.ProjectId));
        var invoices = await invoiceQuery
            .OrderByDescending(i => i.Id).Take(50)
            .Select(i => new { i.Id, i.InvoiceNo, i.InvoiceDate, status = (int)i.Status, i.GrandTotal }).ToListAsync(ct);
        var invoiced = invoices.Sum(i => i.GrandTotal);

        var paymentQuery = _db.Set<Payment>().AsNoTracking().Where(pmt => pmt.ClientId == id);
        if (!admin) paymentQuery = paymentQuery.Where(pmt => visProjectIds!.Contains(pmt.ProjectId));
        var payments = await paymentQuery
            .OrderByDescending(pmt => pmt.Id).Take(50)
            .Select(pmt => new { pmt.Id, pmt.PaymentNo, pmt.ReceivedDate, pmt.Amount, pmt.Method }).ToListAsync(ct);
        var collected = payments.Sum(p => p.Amount);

        var docCount = await _db.Set<Document>().AsNoTracking()
            .CountAsync(d => d.EntityType == "Client" && d.EntityId == id, ct);

        var eid = id.ToString();
        var lastActivity = await _db.Set<AuditLog>().AsNoTracking()
            .Where(a => a.EntityType == "Client" && a.EntityId == eid)
            .OrderByDescending(a => a.WhenUtc).Select(a => (DateTime?)a.WhenUtc).FirstOrDefaultAsync(ct);

        return Ok(new
        {
            client = Map(c),
            stats = new
            {
                totalInquiries = inquiries.Count,
                totalProjects = projects.Count,
                activeProjects = projects.Count(p => p.status == (int)ProjectStatus.InProgress),
                completedProjects = projects.Count(p => p.status == (int)ProjectStatus.Completed || p.status == (int)ProjectStatus.Closed),
                totalQuotations = quotations.Count,
                totalContractValue = contractValue,
                totalInvoiced = invoiced,
                totalCollected = collected,
                outstanding = invoiced - collected,
                contactCount = c.Contacts.Count,
                documentCount = docCount,
                lastActivity,
            },
            inquiries, projects, quotations, invoices, payments,
        });
    }

    // ───────────────────────── Activity timeline ─────────────────────────

    private record TlItem(DateTime WhenUtc, string Kind, string Title, string? Detail, string? Link, string? Who);

    /// <summary>Unified activity timeline: manual notes + record milestones (inquiries/quotations/projects/
    /// invoices/payments) + field-edit audit on the client row. Owner-scoped for non-admins.</summary>
    [HttpGet("{id:long}/timeline"), HasPermission("Clients.Read")]
    public async Task<IActionResult> Timeline(long id, CancellationToken ct)
    {
        if (!await _db.Set<Client>().AsNoTracking().AnyAsync(x => x.Id == id, ct)) return NotFound();

        var admin = _projectScope.IsAdmin;
        var visProjectIds = admin ? null : await _projectScope.VisibleProjectIdsAsync(ct);
        var visInquiryIds = admin ? null : await _salesScope.VisibleInquiryIdsAsync(ct);

        var items = new List<TlItem>();
        var userIds = new HashSet<long>();

        var notes = await _db.Set<ClientNote>().AsNoTracking().Where(n => n.ClientId == id)
            .OrderByDescending(n => n.CreatedAtUtc).Take(100)
            .Select(n => new { n.Body, n.Kind, n.CreatedAtUtc, n.CreatedById }).ToListAsync(ct);

        var iq = _db.Set<Inquiry>().AsNoTracking().Where(i => i.ClientId == id);
        if (!admin) iq = iq.Where(i => visInquiryIds!.Contains(i.Id));
        foreach (var i in await iq.OrderByDescending(i => i.Id).Take(50)
                     .Select(i => new { i.Id, i.InquiryNo, i.ProjectName, i.InquiryDate }).ToListAsync(ct))
            items.Add(new(i.InquiryDate, "Inquiry", $"Inquiry {i.InquiryNo}", i.ProjectName, DeepLinks.For("Inquiry", i.Id), null));

        var qq = _db.Set<Quotation>().AsNoTracking().Where(qn => qn.ClientId == id);
        if (!admin) qq = qq.Where(qn => visInquiryIds!.Contains(qn.Boq!.InquiryId));
        foreach (var qn in await qq.OrderByDescending(x => x.Id).Take(50)
                     .Select(x => new { x.Id, x.QuotationNo, x.GrandTotal, x.CreatedAtUtc }).ToListAsync(ct))
            items.Add(new(qn.CreatedAtUtc, "Quotation", $"Quotation {qn.QuotationNo}", $"{qn.GrandTotal:N3} KWD", DeepLinks.For("Quotation", qn.Id), null));

        var pq = _db.Set<Project>().AsNoTracking().Where(p => p.ClientId == id);
        if (!admin) pq = pq.Where(p => visProjectIds!.Contains(p.Id));
        foreach (var p in await pq.OrderByDescending(x => x.Id).Take(50)
                     .Select(x => new { x.Id, x.ProjectNo, x.Name, x.CreatedAtUtc }).ToListAsync(ct))
            items.Add(new(p.CreatedAtUtc, "Project", $"Project {p.ProjectNo}", p.Name, DeepLinks.For("Project", p.Id), null));

        var invq = _db.Set<Invoice>().AsNoTracking().Where(i => i.ClientId == id);
        if (!admin) invq = invq.Where(i => visProjectIds!.Contains(i.ProjectId));
        foreach (var inv in await invq.OrderByDescending(x => x.Id).Take(50)
                     .Select(x => new { x.Id, x.InvoiceNo, x.GrandTotal, x.InvoiceDate }).ToListAsync(ct))
            items.Add(new(inv.InvoiceDate, "Invoice", $"Invoice {inv.InvoiceNo}", $"{inv.GrandTotal:N3} KWD", DeepLinks.For("Invoice", inv.Id), null));

        var payq = _db.Set<Payment>().AsNoTracking().Where(pm => pm.ClientId == id);
        if (!admin) payq = payq.Where(pm => visProjectIds!.Contains(pm.ProjectId));
        foreach (var pm in await payq.OrderByDescending(x => x.Id).Take(50)
                     .Select(x => new { x.Id, x.PaymentNo, x.Amount, x.ReceivedDate }).ToListAsync(ct))
            items.Add(new(pm.ReceivedDate, "Payment", $"Payment {pm.PaymentNo}", $"{pm.Amount:N3} KWD received", DeepLinks.For("Payment", pm.Id), null));

        var eid = id.ToString();
        var audit = await _db.Set<AuditLog>().AsNoTracking()
            .Where(a => a.EntityType == "Client" && a.EntityId == eid)
            .OrderByDescending(a => a.WhenUtc).Take(30)
            .Select(a => new { a.Action, a.WhenUtc, a.UserId }).ToListAsync(ct);

        // Resolve user display names in one pass.
        foreach (var n in notes) if (n.CreatedById.HasValue) userIds.Add(n.CreatedById.Value);
        foreach (var a in audit) if (a.UserId.HasValue) userIds.Add(a.UserId.Value);
        var names = userIds.Count == 0 ? new Dictionary<long, string>() :
            await _db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? Who(long? uid) => uid.HasValue && names.TryGetValue(uid.Value, out var nm) ? nm : null;

        foreach (var n in notes)
            items.Add(new(n.CreatedAtUtc, string.IsNullOrWhiteSpace(n.Kind) ? "Note" : n.Kind!, n.Kind ?? "Note", n.Body, null, Who(n.CreatedById)));
        foreach (var a in audit)
            items.Add(new(a.WhenUtc, "Record", $"Client {a.Action}", null, null, Who(a.UserId)));

        var data = items.OrderByDescending(x => x.WhenUtc).Take(120)
            .Select(x => new { whenUtc = x.WhenUtc, kind = x.Kind, title = x.Title, detail = x.Detail, link = x.Link, who = x.Who });
        return Ok(new { data });
    }

    // ───────────────────────── Notes ─────────────────────────

    public record NoteInput(string Body, string? Kind);

    [HttpPost("{id:long}/notes"), HasPermission("Clients.Edit")]
    public async Task<IActionResult> AddNote(long id, [FromBody] NoteInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Body)) return BadRequest(new ProblemDetails { Title = "Note text is required" });
        if (!await _db.Set<Client>().AnyAsync(x => x.Id == id, ct)) return NotFound();
        var n = new ClientNote { ClientId = id, Body = input.Body.Trim(), Kind = string.IsNullOrWhiteSpace(input.Kind) ? "Note" : input.Kind!.Trim() };
        _db.Set<ClientNote>().Add(n);
        await _db.SaveChangesAsync(ct);
        return Ok(new { n.Id });
    }

    [HttpDelete("{id:long}/notes/{noteId:long}"), HasPermission("Clients.Edit")]
    public async Task<IActionResult> DeleteNote(long id, long noteId, CancellationToken ct)
    {
        var n = await _db.Set<ClientNote>().FirstOrDefaultAsync(x => x.Id == noteId && x.ClientId == id, ct);
        if (n is null) return NotFound();
        _db.Set<ClientNote>().Remove(n);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ───────────────────────── Create / Update / Delete ─────────────────────────

    [HttpPost, HasPermission("Clients.Create")]
    public async Task<IActionResult> Create([FromBody] ClientInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Client name is required" });
        var status = ToEnum(input.Status, ClientStatus.Active);
        var c = new Client
        {
            ClientCode = await _numbers.NextAsync("CLIENT", null, ct),
            Name = input.Name.Trim(), ShortName = input.ShortName?.Trim(),
            Type = ToEnum(input.Type, ClientType.Company),
            Relationship = ToEnum(input.Relationship, ClientRelationship.Client),
            Status = status, IsActive = ActiveFrom(status),
            CompanyName = input.CompanyName?.Trim(), CommercialReg = input.CommercialReg?.Trim(),
            TaxNumber = input.TaxNumber?.Trim(), Industry = input.Industry?.Trim(),
            Size = input.Size.HasValue ? (ClientSize)input.Size.Value : null, Website = input.Website?.Trim(),
            ContactPerson = input.ContactPerson?.Trim(), Designation = input.Designation?.Trim(),
            Mobile = input.Mobile?.Trim(), Email = input.Email?.Trim(), OfficePhone = input.OfficePhone?.Trim(),
            Country = input.Country?.Trim(), City = input.City?.Trim(), Area = input.Area?.Trim(),
            Address = input.Address?.Trim(), AddressLine2 = input.AddressLine2?.Trim(),
            MapLat = input.MapLat, MapLng = input.MapLng,
            CreditLimit = input.CreditLimit, PaymentTerms = input.PaymentTerms?.Trim(),
            Currency = string.IsNullOrWhiteSpace(input.Currency) ? "KWD" : input.Currency!.Trim(),
            PaymentMethod = input.PaymentMethod?.Trim(),
            Category = input.Category?.Trim(), Segment = input.Segment?.Trim(), LeadSource = input.LeadSource?.Trim(),
        };
        ApplyContacts(c, input.Contacts);
        _db.Set<Client>().Add(c);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(c));
    }

    [HttpPut("{id:long}"), HasPermission("Clients.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] ClientInput input, CancellationToken ct)
    {
        var c = await _db.Set<Client>().Include(x => x.Contacts).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Client name is required" });
        var status = ToEnum(input.Status, c.Status);
        c.Name = input.Name.Trim(); c.ShortName = input.ShortName?.Trim();
        c.Type = ToEnum(input.Type, c.Type);
        c.Relationship = ToEnum(input.Relationship, c.Relationship);
        c.Status = status; c.IsActive = ActiveFrom(status);
        c.CompanyName = input.CompanyName?.Trim(); c.CommercialReg = input.CommercialReg?.Trim();
        c.TaxNumber = input.TaxNumber?.Trim(); c.Industry = input.Industry?.Trim();
        c.Size = input.Size.HasValue ? (ClientSize)input.Size.Value : null; c.Website = input.Website?.Trim();
        c.ContactPerson = input.ContactPerson?.Trim(); c.Designation = input.Designation?.Trim();
        c.Mobile = input.Mobile?.Trim(); c.Email = input.Email?.Trim(); c.OfficePhone = input.OfficePhone?.Trim();
        c.Country = input.Country?.Trim(); c.City = input.City?.Trim(); c.Area = input.Area?.Trim();
        c.Address = input.Address?.Trim(); c.AddressLine2 = input.AddressLine2?.Trim();
        c.MapLat = input.MapLat; c.MapLng = input.MapLng;
        c.CreditLimit = input.CreditLimit; c.PaymentTerms = input.PaymentTerms?.Trim();
        c.Currency = string.IsNullOrWhiteSpace(input.Currency) ? "KWD" : input.Currency!.Trim();
        c.PaymentMethod = input.PaymentMethod?.Trim();
        c.Category = input.Category?.Trim(); c.Segment = input.Segment?.Trim(); c.LeadSource = input.LeadSource?.Trim();

        // Replace-all child contacts (RemoveRange, never Clear — keeps EF change tracking correct).
        _db.Set<ClientContact>().RemoveRange(c.Contacts);
        c.Contacts = new List<ClientContact>();
        ApplyContacts(c, input.Contacts);

        Concurrency.Stamp(_db, c, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(c));
    }

    [HttpDelete("{id:long}"), HasPermission("Clients.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var c = await _db.Set<Client>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (await _db.Set<Project>().AnyAsync(p => p.ClientId == id, ct))
            return BadRequest(new ProblemDetails { Title = "Cannot delete a client that has projects" });
        if (await _db.Set<Inquiry>().AnyAsync(i => i.ClientId == id, ct))
            return BadRequest(new ProblemDetails { Title = "Cannot delete a client that has inquiries" });
        _db.Set<Client>().Remove(c);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ───────────────────────── helpers ─────────────────────────

    private static void ApplyContacts(Client c, IEnumerable<ContactInput>? contacts)
    {
        if (contacts is null) return;
        int order = 0;
        foreach (var k in contacts)
        {
            if (string.IsNullOrWhiteSpace(k.Name)) continue;
            c.Contacts.Add(new ClientContact
            {
                Name = k.Name.Trim(), Role = k.Role?.Trim(), Designation = k.Designation?.Trim(),
                Email = k.Email?.Trim(), Mobile = k.Mobile?.Trim(), OfficePhone = k.OfficePhone?.Trim(),
                IsPrimary = k.IsPrimary, SortOrder = k.SortOrder != 0 ? k.SortOrder : order++,
            });
        }
    }

    private static TEnum ToEnum<TEnum>(int value, TEnum fallback) where TEnum : struct, Enum =>
        Enum.IsDefined(typeof(TEnum), value) ? (TEnum)Enum.ToObject(typeof(TEnum), value) : fallback;
}
