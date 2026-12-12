namespace Tally.Web.Infrastructure.Data;

/// <summary>
/// The certificate that encrypts data protection keys before they are written to the database.
/// Leave Path empty to store keys unencrypted, as local development does.
/// </summary>
public sealed class KeyEncryptionOptions
{
    public const string Section = "DataProtection:Certificate";

    /// <summary>Path to a PKCS#12 (.pfx) file holding the certificate and its private key.</summary>
    public string? Path { get; set; }

    /// <summary>Password for the .pfx file. Supply it through the environment, never in a committed file.</summary>
    public string? Password { get; set; }
}
