namespace GRC.Application.Abstractions;

/// <summary>
/// Concurrency-safe, configurable document numbering. The implementation increments the
/// matching NumberSequence atomically (UPDLOCK) so concurrent callers never collide.
/// </summary>
public interface INumberGenerator
{
    /// <param name="key">Sequence key, e.g. "PROJECT", "PO", "INVOICE".</param>
    /// <param name="projectId">Set only for project-scoped sequences.</param>
    Task<string> NextAsync(string key, long? projectId = null, CancellationToken cancellationToken = default);
}
