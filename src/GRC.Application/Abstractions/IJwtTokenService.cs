using GRC.Domain.Entities;

namespace GRC.Application.Abstractions;

public interface IJwtTokenService
{
    /// <summary>Issues a signed JWT carrying the user's id, roles and permission codes.</summary>
    (string token, DateTime expiresUtc) CreateAccessToken(
        User user, IEnumerable<string> roles, IEnumerable<string> permissions);

    string CreateRefreshToken();
}
