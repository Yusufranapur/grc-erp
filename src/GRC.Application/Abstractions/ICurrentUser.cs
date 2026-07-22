namespace GRC.Application.Abstractions;

/// <summary>The authenticated principal for the current request (resolved from the JWT).</summary>
public interface ICurrentUser
{
    long? UserId { get; }
    string? UserName { get; }
    bool IsAuthenticated { get; }
    bool IsSuperAdmin { get; }
    IReadOnlyCollection<string> Roles { get; }
    IReadOnlyCollection<string> Permissions { get; }

    bool HasPermission(string permissionCode);
}
