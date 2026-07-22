using System.IO;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using Microsoft.AspNetCore.Http;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

// ───────────────────────── Documents (metadata register) ─────────────────────────
[ApiController]
[Route("api/v1/documents")]
public class DocumentsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IProjectScope _scope;
    public DocumentsController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IProjectScope scope)
    { _db = db; _numbers = numbers; _current = current; _scope = scope; }

    public record DocumentDto(long Id, string DocNo, long? ProjectId, string? ProjectName, string EntityType, long EntityId,
        string? Category, string FileName, string FilePath, string? ContentType, long SizeBytes, string? UploadedByName, DateTime CreatedAtUtc, bool HasFile);
    public record DocumentInput(long? ProjectId, string EntityType, long EntityId, string? Category, string FileName, string FilePath, string? ContentType, long SizeBytes);

    private IQueryable<Document> Q() => _db.Set<Document>().Include(d => d.Project).Include(d => d.UploadedBy);
    private static DocumentDto Map(Document d) => new(d.Id, d.DocNo, d.ProjectId, d.Project?.Name, d.EntityType, d.EntityId, d.Category, d.FileName, d.FilePath, d.ContentType, d.SizeBytes, d.UploadedBy?.FullName, d.CreatedAtUtc, d.FileData != null);

    [HttpGet, HasPermission("Documents.Read")]
    public async Task<IActionResult> List([FromQuery] long? projectId, [FromQuery] string? entityType, [FromQuery] long? entityId, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (projectId.HasValue) query = query.Where(d => d.ProjectId == projectId);
        if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(d => d.EntityType == entityType);
        if (entityId.HasValue) query = query.Where(d => d.EntityId == entityId);   // scope attachments to one record
        if (createdById.HasValue) query = query.Where(d => d.CreatedById == createdById);
        if (from.HasValue) query = query.Where(d => d.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(d => d.CreatedAtUtc < to.Value.AddDays(1));
        // Non-admins see project docs for their projects + non-project docs they uploaded (not everyone's).
        if (!_scope.IsAdmin) { var __ids = await _scope.VisibleProjectIdsAsync(ct); var __uid = _current.UserId; query = query.Where(d => (d.ProjectId != null && __ids.Contains(d.ProjectId.Value)) || (d.ProjectId == null && d.CreatedById == __uid)); }
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => d.DocNo.Contains(q) || d.FileName.Contains(q));
        var total = await query.CountAsync(ct);
        // Project in-query so the (potentially large) FileData bytes are NEVER loaded for list/grid views.
        var rows = await query.OrderByDescending(d => d.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new DocumentDto(d.Id, d.DocNo, d.ProjectId, d.Project!.Name, d.EntityType, d.EntityId,
                d.Category, d.FileName, d.FilePath, d.ContentType, d.SizeBytes, d.UploadedBy!.FullName, d.CreatedAtUtc, d.FileData != null))
            .ToListAsync(ct);
        return Ok(new { data = rows, page, pageSize, total });
    }

    [HttpPost, HasPermission("Documents.Create")]
    public async Task<IActionResult> Create([FromBody] DocumentInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.FileName)) return BadRequest(new ProblemDetails { Title = "File name is required" });
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        var d = new Document
        {
            DocNo = await _numbers.NextAsync("DOCUMENT", null, ct),
            ProjectId = i.ProjectId,
            EntityType = string.IsNullOrWhiteSpace(i.EntityType) ? "Project" : i.EntityType,
            EntityId = i.EntityId,
            Category = i.Category,
            FileName = i.FileName,
            FilePath = i.FilePath,
            ContentType = i.ContentType,
            SizeBytes = i.SizeBytes,
            UploadedById = _current.UserId
        };
        _db.Set<Document>().Add(d); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == d.Id, ct)));
    }

    [HttpPut("{id:long}"), HasPermission("Documents.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] DocumentInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.FileName)) return BadRequest(new ProblemDetails { Title = "File name is required" });
        var d = await _db.Set<Document>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (d.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(d.ProjectId.Value)) return NotFound();
        if (i.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(i.ProjectId.Value)) return NotFound();
        d.ProjectId = i.ProjectId;
        d.EntityType = string.IsNullOrWhiteSpace(i.EntityType) ? "Project" : i.EntityType;
        d.EntityId = i.EntityId;
        d.Category = i.Category;
        d.FileName = i.FileName;
        d.FilePath = i.FilePath;
        d.ContentType = i.ContentType;
        d.SizeBytes = i.SizeBytes;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Documents.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var d = await _db.Set<Document>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (d.ProjectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(d.ProjectId.Value)) return NotFound();
        _db.Set<Document>().Remove(d); await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private const long MaxUploadBytes = 52_428_800; // 50 MB (matches the IIS request cap)

    // Reject files that could execute on a server/client if opened. Everything else (docs, images, PDFs, CAD,
    // archives, spreadsheets…) is allowed — this is a construction ERP document register, not a general host.
    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".com", ".msi", ".msp", ".scr", ".pif", ".cpl", ".jar",
        ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".sh", ".reg",
        ".lnk", ".gadget", ".application", ".ade", ".adp", ".chm", ".ins", ".isp", ".mde", ".sct",
        // Active markup: can carry <script> and would run if ever previewed inline or opened by the user.
        ".html", ".htm", ".xhtml", ".shtml", ".svg", ".svgz", ".xml", ".xsl", ".xslt", ".mht", ".mhtml", ".swf"
    };

    // Content-types we refuse to echo back verbatim on download — served as an opaque octet-stream instead,
    // so a browser can never be tricked into rendering stored markup inline in our origin.
    private static bool IsRenderableType(string? ct) => ct is not null &&
        (ct.Contains("html", StringComparison.OrdinalIgnoreCase)
         || ct.Contains("svg", StringComparison.OrdinalIgnoreCase)
         || ct.Contains("xml", StringComparison.OrdinalIgnoreCase)
         || ct.Contains("javascript", StringComparison.OrdinalIgnoreCase));

    /// <summary>Upload an actual file (multipart). Stored as bytes in the DB; attach to any record via entityType+entityId.</summary>
    [HttpPost("upload"), HasPermission("Documents.Create"), RequestSizeLimit(MaxUploadBytes)]
    public async Task<IActionResult> Upload([FromForm] IFormFile? file, [FromForm] long? projectId, [FromForm] string? entityType,
        [FromForm] long entityId, [FromForm] string? category, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new ProblemDetails { Title = "Choose a file to upload" });
        if (file.Length > MaxUploadBytes) return BadRequest(new ProblemDetails { Title = "File exceeds the 50 MB limit" });
        var ext = Path.GetExtension(file.FileName ?? "");
        if (BlockedExtensions.Contains(ext)) return BadRequest(new ProblemDetails { Title = $"Files of type {ext} are not allowed for security reasons" });
        if (projectId != null && !_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(projectId.Value)) return NotFound();

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var d = new Document
        {
            DocNo = await _numbers.NextAsync("DOCUMENT", null, ct),
            ProjectId = projectId,
            EntityType = string.IsNullOrWhiteSpace(entityType) ? "Project" : entityType,
            EntityId = entityId,
            Category = category,
            FileName = Path.GetFileName(file.FileName) ?? "file",
            FilePath = "(db)",
            ContentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
            SizeBytes = file.Length,
            FileData = ms.ToArray(),
            UploadedById = _current.UserId,
        };
        _db.Set<Document>().Add(d); await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == d.Id, ct)));
    }

    /// <summary>Stream the stored file back to the caller.</summary>
    [HttpGet("{id:long}/download"), HasPermission("Documents.Read")]
    public async Task<IActionResult> Download(long id, CancellationToken ct)
    {
        var d = await _db.Set<Document>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (d.ProjectId != null)
        {
            if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(d.ProjectId.Value)) return NotFound();
        }
        // A non-project attachment (e.g. on a vendor invoice / HR record) has no project to gate on — restrict it
        // to an admin or the uploader instead of letting every Documents.Read holder pull it (IDOR).
        else if (!_scope.IsAdmin && d.CreatedById != _current.UserId) return NotFound();
        if (d.FileData is null || d.FileData.Length == 0) return NotFound(new ProblemDetails { Title = "This document has no uploaded file (metadata only)" });
        // Never echo a renderable/markup content-type back (defence-in-depth vs stored XSS): downgrade to
        // octet-stream so the browser downloads it, never renders it in our origin. Always attachment.
        var safeType = IsRenderableType(d.ContentType) || string.IsNullOrWhiteSpace(d.ContentType) ? "application/octet-stream" : d.ContentType;
        return File(d.FileData, safeType, d.FileName);
    }
}
