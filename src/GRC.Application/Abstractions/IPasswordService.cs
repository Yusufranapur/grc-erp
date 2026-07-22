namespace GRC.Application.Abstractions;

/// <summary>Password hashing/verification (backed by ASP.NET Core's battle-tested PasswordHasher).</summary>
public interface IPasswordService
{
    string Hash(string password);
    bool Verify(string hash, string password);
}
