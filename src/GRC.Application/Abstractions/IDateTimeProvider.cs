namespace GRC.Application.Abstractions;

/// <summary>Abstracts the clock so audit timestamps and tests are deterministic.</summary>
public interface IDateTimeProvider
{
    DateTime UtcNow { get; }
}
