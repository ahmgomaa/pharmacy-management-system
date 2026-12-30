using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString, JwtOptions jwtOptions)
    {
        services.AddDbContext<PmsDbContext>(options => options.UseNpgsql(connectionString));
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IPasswordHasher, Argon2idPasswordHasher>();
        services.AddSingleton<ITokenHasher, Sha256TokenHasher>();
        services.AddSingleton(jwtOptions);
        services.AddScoped<MutableRequestContext>();
        services.AddScoped<ICurrentRequestContext>(sp => sp.GetRequiredService<MutableRequestContext>());
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<ITokenIssuer, JwtTokenService>();
        services.AddScoped<IIdentityDirectory, UserDirectory>();
        services.AddScoped<IItemImportWriter, EfItemImportWriter>();
        services.AddScoped<ISaleRepository, EfSaleRepository>();
        services.AddScoped<ISaleWriteRepository, EfSaleWriteRepository>();
        services.AddScoped<ISalesReturnWriteRepository, EfSalesReturnWriteRepository>();
        services.AddScoped<IShiftRepository, EfShiftRepository>();
        services.AddScoped<IRegisterRepository, EfRegisterRepository>();
        return services;
    }
}
