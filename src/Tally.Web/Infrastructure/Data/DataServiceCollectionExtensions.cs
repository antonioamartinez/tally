using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Tally.Web.Infrastructure.Data.Audit;

namespace Tally.Web.Infrastructure.Data;

public static class DataServiceCollectionExtensions
{
    public static IServiceCollection AddTallyData(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var options = configuration.GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? new DatabaseOptions();
        var connectionString = configuration.GetConnectionString("Tally")
            ?? throw new InvalidOperationException("Connection string 'Tally' is not configured.");

        services.AddHttpContextAccessor();
        services.AddSingleton<AuditInterceptor>();

        // Services depend on the abstract TallyDbContext; the provider picks the concrete type.
        _ = options.Provider switch
        {
            DatabaseProvider.Sqlite => services.AddDbContext<TallyDbContext, SqliteTallyDbContext>(
                (sp, o) => o.UseSqlite(connectionString).AddInterceptors(sp.GetRequiredService<AuditInterceptor>())),
            DatabaseProvider.Postgres => services.AddDbContext<TallyDbContext, PostgresTallyDbContext>(
                (sp, o) => o.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<AuditInterceptor>())),
            _ => throw new InvalidOperationException($"Unsupported database provider '{options.Provider}'."),
        };

        // Registered before data protection so migrations run before the key ring is first read.
        services.AddHostedService<DatabaseInitializer>();

        var dataProtection = services.AddDataProtection()
            .SetApplicationName("Tally")
            .PersistKeysToDbContext<TallyDbContext>();

        // With a certificate the keys are encrypted before they reach the database, and the same
        // certificate decrypts them, so it doesn't have to be in the machine's certificate store.
        // Without one the framework stores them unencrypted and logs a warning saying so.
        var keyEncryption = configuration.GetSection(KeyEncryptionOptions.Section).Get<KeyEncryptionOptions>();
        if (!string.IsNullOrWhiteSpace(keyEncryption?.Path))
        {
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(keyEncryption.Path, keyEncryption.Password);
            if (!certificate.HasPrivateKey)
            {
                throw new InvalidOperationException(
                    $"The data protection certificate in '{keyEncryption.Path}' has no private key, so it can't decrypt keys.");
            }

            dataProtection.ProtectKeysWithCertificate(certificate);
        }

        services.AddHealthChecks().AddDbContextCheck<TallyDbContext>("database");
        return services;
    }
}
