using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tally.Web.Infrastructure.Data;

namespace Tally.IntegrationTests;

public sealed class DataProtectionTests : IDisposable
{
    private const string CertificatePassword = "test-only-pfx-password";
    private readonly string _certificatePath = Path.Combine(Path.GetTempPath(), $"tally-dp-{Guid.NewGuid():N}.pfx");

    public DataProtectionTests()
    {
        // A throwaway self-signed certificate, made fresh for each test.
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=tally-data-protection-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(_certificatePath, certificate.Export(X509ContentType.Pfx, CertificatePassword));
    }

    [Fact]
    public async Task Keys_are_stored_encrypted_and_a_restarted_app_with_the_certificate_can_read_them()
    {
        await using var database = new TallyAppFactory();
        string protectedPayload;
        List<string> keys;
        using (var first = WithCertificate(database))
        {
            protectedPayload = Protector(first).Protect("signed-in session");
            keys = await StoredKeysAsync(first);
        }

        Assert.NotEmpty(keys);
        Assert.All(keys, xml =>
        {
            Assert.Contains("EncryptedXmlDecryptor", xml);
            Assert.DoesNotContain("masterKey", xml);
        });

        // A second instance, as after a redeploy, reads the keys from the database and decrypts
        // them with the certificate from configuration.
        using var restarted = WithCertificate(database);
        Assert.Equal("signed-in session", Protector(restarted).Unprotect(protectedPayload));
    }

    [Fact]
    public async Task Without_the_certificate_the_stored_keys_cannot_be_used()
    {
        await using var database = new TallyAppFactory();
        string protectedPayload;
        using (var withCertificate = WithCertificate(database))
        {
            protectedPayload = Protector(withCertificate).Protect("signed-in session");
        }

        using var withoutCertificate = database.WithWebHostBuilder(_ => { });

        Assert.ThrowsAny<CryptographicException>(() => Protector(withoutCertificate).Unprotect(protectedPayload));
    }

    [Fact]
    public async Task Without_a_certificate_configured_keys_are_stored_unencrypted_as_before()
    {
        await using var app = new TallyAppFactory();

        Protector(app).Protect("signed-in session");

        var keys = await StoredKeysAsync(app);
        Assert.NotEmpty(keys);
        Assert.All(keys, xml => Assert.Contains("masterKey", xml));
    }

    public void Dispose() => File.Delete(_certificatePath);

    private WebApplicationFactory<Program> WithCertificate(TallyAppFactory database) =>
        database.WithWebHostBuilder(builder => builder
            .UseSetting("DataProtection:Certificate:Path", _certificatePath)
            .UseSetting("DataProtection:Certificate:Password", CertificatePassword));

    private static IDataProtector Protector(WebApplicationFactory<Program> app) =>
        app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("tests");

    // Read through the host that wrote the keys. Starting another host without the certificate
    // would make it write a fresh unencrypted key of its own.
    private static async Task<List<string>> StoredKeysAsync(WebApplicationFactory<Program> app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();
        return await db.DataProtectionKeys.Select(k => k.Xml!).ToListAsync(TestContext.Current.CancellationToken);
    }
}
