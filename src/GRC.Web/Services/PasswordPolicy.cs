using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Central password-strength policy (medium / banking-grade-lite). Tunable via AppSettings:
///   Security.PasswordMinLength (default 8). Rules: min length, at least one letter AND one digit,
///   not equal to the username, and not a well-known weak password. Returns an error message or null.
/// </summary>
public static class PasswordPolicy
{
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "passw0rd", "12345678", "123456789", "1234567890",
        "qwerty123", "letmein1", "admin123", "welcome1", "changeme", "changeme!2026", "iloveyou1",
    };

    public static async Task<int> MinLengthAsync(IAppDbContext db, CancellationToken ct)
    {
        var raw = await db.Set<AppSetting>().AsNoTracking()
            .Where(s => s.Key == "Security.PasswordMinLength").Select(s => s.Value).FirstOrDefaultAsync(ct);
        return int.TryParse(raw, out var v) && v >= 6 ? v : 8;
    }

    /// <summary>Null when acceptable; otherwise a human-readable reason. Enterprise complexity: min length +
    /// upper + lower + digit + special char, not the username, and not a well-known weak password. Only
    /// enforced when a password is SET (create / change / reset) — existing sign-ins are never re-validated.</summary>
    public static string? Validate(string? password, string? userName, int minLength)
    {
        var p = password ?? "";
        if (p.Length < minLength) return $"Password must be at least {minLength} characters.";
        if (!p.Any(char.IsUpper)) return "Password must contain at least one uppercase letter.";
        if (!p.Any(char.IsLower)) return "Password must contain at least one lowercase letter.";
        if (!p.Any(char.IsDigit)) return "Password must contain at least one number.";
        if (!p.Any(ch => !char.IsLetterOrDigit(ch))) return "Password must contain at least one special character (e.g. ! @ # $ % & *).";
        if (!string.IsNullOrWhiteSpace(userName) && string.Equals(p, userName, StringComparison.OrdinalIgnoreCase))
            return "Password cannot be the same as the username.";
        if (Common.Contains(p.Trim())) return "That password is too common — choose a less predictable one.";
        return null;
    }

    /// <summary>Convenience: load the min length then validate.</summary>
    public static async Task<string?> ValidateAsync(IAppDbContext db, string? password, string? userName, CancellationToken ct) =>
        Validate(password, userName, await MinLengthAsync(db, ct));
}
