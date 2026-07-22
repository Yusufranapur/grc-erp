using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GRC.Infrastructure.Numbering;

/// <summary>
/// Concurrency-safe document numbering. The increment is a single atomic UPDATE with UPDLOCK,
/// so two concurrent callers can never receive the same number. Formats are configurable per sequence.
/// </summary>
public sealed class NumberGenerator : INumberGenerator
{
    private readonly AppDbContext _db;

    public NumberGenerator(AppDbContext db) => _db = db;

    public async Task<string> NextAsync(string key, long? projectId = null, CancellationToken ct = default)
    {
        var seq = await _db.NumberSequences
            .FirstOrDefaultAsync(s => s.Key == key && s.ProjectId == projectId, ct);

        if (seq is null)
        {
            seq = DefaultFor(key, projectId);
            _db.NumberSequences.Add(seq);
            await _db.SaveChangesAsync(ct);
        }

        // Atomic: increment and return the new NextValue in one round trip, holding an update lock.
        // NOTE: UPDATE…OUTPUT is non-composable, so materialize directly (no First/Where which would
        // make EF wrap it in a SELECT and throw "non-composable SQL").
        var rows = await _db.Database
            .SqlQuery<long>($@"UPDATE NumberSequences WITH (ROWLOCK, UPDLOCK)
                               SET NextValue = NextValue + 1
                               OUTPUT INSERTED.NextValue AS [Value]
                               WHERE Id = {seq.Id}")
            .ToListAsync(ct);

        var assigned = rows[0] - 1; // the value we just consumed (NextValue is "next to assign")
        return Format(seq, assigned, projectId);
    }

    private static string Format(NumberSequence s, long value, long? projectId)
    {
        var seqStr = value.ToString().PadLeft(Math.Max(s.Pad, 1), '0');
        return s.Format
            .Replace("{prefix}", s.Prefix)
            .Replace("{year}", (s.Year ?? DateTime.UtcNow.Year).ToString())
            .Replace("{seq}", seqStr)
            .Replace("{project}", projectId?.ToString() ?? string.Empty);
    }

    // Safety-net sequence if one wasn't seeded; the Phase-1 seeder pre-creates the real set.
    private static NumberSequence DefaultFor(string key, long? projectId) => new()
    {
        Key = key,
        Prefix = key.Length > 4 ? key[..4].ToUpperInvariant() : key.ToUpperInvariant(),
        Pad = 4,
        NextValue = 1,
        Scope = projectId.HasValue ? SequenceScope.Project : SequenceScope.Global,
        ProjectId = projectId,
        Format = "{prefix}-{seq}",
        IsActive = true,
    };
}
