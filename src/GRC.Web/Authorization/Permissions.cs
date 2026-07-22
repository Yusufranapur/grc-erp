using GRC.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace GRC.Web.Authorization;

/// <summary>Segregation-of-duties helpers enforcing the "never approve your own request" rule.</summary>
public static class Sod
{
    /// <summary>True if the current user must NOT approve a document they created (super admin may override).</summary>
    public static bool BlocksSelfApproval(ICurrentUser user, long? creatorId) =>
        !user.IsSuperAdmin && user.UserId.HasValue && creatorId.HasValue && user.UserId == creatorId;
}

/// <summary>Requires a specific permission code, e.g. [HasPermission("Users.Edit")].</summary>
public sealed class HasPermissionAttribute : AuthorizeAttribute
{
    public const string Prefix = "PERM:";
    public HasPermissionAttribute(string permission) => Policy = Prefix + permission;
}

public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public string Permission { get; }
    public PermissionRequirement(string permission) => Permission = permission;
}

/// <summary>Turns "PERM:Module.Action" policy names into a PermissionRequirement on the fly.</summary>
public sealed class PermissionPolicyProvider : IAuthorizationPolicyProvider
{
    private readonly DefaultAuthorizationPolicyProvider _fallback;
    public PermissionPolicyProvider(IOptions<AuthorizationOptions> options) => _fallback = new DefaultAuthorizationPolicyProvider(options);

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _fallback.GetDefaultPolicyAsync();
    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _fallback.GetFallbackPolicyAsync();

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (policyName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            var permission = policyName[Prefix.Length..];
            var policy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(permission))
                .Build();
            return Task.FromResult<AuthorizationPolicy?>(policy);
        }
        return _fallback.GetPolicyAsync(policyName);
    }

    private const string Prefix = HasPermissionAttribute.Prefix;
}

/// <summary>Super admin passes everything; otherwise the exact code or the module's FullControl grants access.</summary>
public sealed class PermissionHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var user = context.User;
        if (user.HasClaim("superadmin", "true"))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var module = requirement.Permission.Split('.')[0];
        var hasExact = user.HasClaim("perm", requirement.Permission);
        var hasFull = user.HasClaim("perm", $"{module}.FullControl");
        if (hasExact || hasFull) context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
