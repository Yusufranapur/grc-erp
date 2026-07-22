namespace GRC.Web.Services;

/// <summary>Small server-side validation helpers for money/quantity/percentage inputs. Controllers call
/// <see cref="First"/> and return a 400 with the first message. These are the app-layer complement to the
/// DB CHECK constraints — they give a friendly message instead of a raw constraint violation, and catch
/// ranges (e.g. a discount % over 100) that a simple ">= 0" DB check can't express.</summary>
public static class InputGuards
{
    /// <summary>First failing message, or null if all pass. Usage: if (InputGuards.First(...) is { } err) return BadRequest(...).</summary>
    public static string? First(params string?[] checks)
    {
        foreach (var c in checks) if (c is not null) return c;
        return null;
    }

    public static string? Pct(string name, decimal v) => v is < 0m or > 100m ? $"{name} must be between 0 and 100." : null;
    public static string? NonNeg(string name, decimal v) => v < 0m ? $"{name} cannot be negative." : null;
    public static string? Positive(string name, decimal v) => v <= 0m ? $"{name} must be greater than zero." : null;
}
