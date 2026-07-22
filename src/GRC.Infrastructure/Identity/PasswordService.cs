using GRC.Application.Abstractions;
using Microsoft.AspNetCore.Identity;

namespace GRC.Infrastructure.Identity;

/// <summary>Wraps ASP.NET Core's PBKDF2 PasswordHasher without pulling in the full Identity stack.</summary>
public sealed class PasswordService : IPasswordService
{
    private static readonly object Subject = new();
    private readonly PasswordHasher<object> _hasher = new();

    public string Hash(string password) => _hasher.HashPassword(Subject, password);

    public bool Verify(string hash, string password) =>
        _hasher.VerifyHashedPassword(Subject, hash, password) != PasswordVerificationResult.Failed;
}
