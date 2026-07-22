using GRC.Application.Abstractions;
using GRC.Application.Common;
using GRC.Infrastructure.Common;
using GRC.Infrastructure.Identity;
using GRC.Infrastructure.Numbering;
using GRC.Infrastructure.Persistence;
using GRC.Infrastructure.Persistence.Interceptors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GRC.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<JwtSettings>(config.GetSection("Jwt"));

        services.AddScoped<AuditableEntityInterceptor>();

        var cs = config.GetConnectionString("Default")
                 ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

        // NOTE deliberately NOT EnableRetryOnFailure: the retrying execution strategy throws on
        // user-initiated transactions, and six money paths use BeginTransactionAsync (custody
        // top-up/cancel/void, inventory ops, the approval finalizer). Startup resilience is a
        // connect-gate in Program.cs instead; idle-connection resiliency comes from the
        // connection string (ConnectRetryCount/Interval), which is transaction-safe.
        services.AddDbContext<AppDbContext>((sp, options) =>
            options.UseSqlServer(cs, sql => sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
                   .AddInterceptors(sp.GetRequiredService<AuditableEntityInterceptor>()));

        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddScoped<INumberGenerator, NumberGenerator>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddSingleton<IPasswordService, PasswordService>();
        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();

        return services;
    }
}
