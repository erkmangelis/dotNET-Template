using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Acme.Notes.Api.Features.Auth;

/// <summary>Settings for the Data Protection key ring, bound from <c>DataProtection</c>.</summary>
internal sealed class DataProtectionKeyOptions
{
    public const string SectionName = "DataProtection";

    /// <summary>
    /// The certificate that encrypts the keys in the database: PEM text with the certificate and its
    /// private key, or that PEM encoded as base64 so it fits on one line of an .env file.
    /// <c>scripts/dataprotection-certificate.sh</c> makes one.
    /// </summary>
    public string? Certificate { get; set; }

    /// <summary>Certificates used before <see cref="Certificate"/>, still needed to read keys they encrypted.</summary>
    public string[] PreviousCertificates { get; set; } = [];

    /// <summary>Run outside Development without a certificate, keeping keys unencrypted. Not recommended.</summary>
    public bool AllowUnencryptedKeys { get; set; }
}

/// <summary>
/// The keys behind bearer tokens, refresh tokens, cookies and Identity's email and reset codes. They
/// are stored in the database so every instance shares them and they survive restarts; here they are
/// also encrypted with a certificate (ASVS 11), so a database backup alone cannot forge a sign-in.
/// </summary>
internal static class DataProtectionKeys
{
    public static WebApplicationBuilder AddDataProtectionKeys(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(DataProtectionKeyOptions.SectionName).Get<DataProtectionKeyOptions>() ?? new();
        var dataProtection = builder.Services.AddDataProtection()
            .SetApplicationName("Acme.Notes")
            .PersistKeysToDbContext<AppDbContext>();

        if (!string.IsNullOrWhiteSpace(options.Certificate))
        {
            var current = Load(options.Certificate, $"{DataProtectionKeyOptions.SectionName}:Certificate");
            var previous = options.PreviousCertificates
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select((value, index) => Load(value, $"{DataProtectionKeyOptions.SectionName}:PreviousCertificates:{index}"));
            dataProtection.ProtectKeysWithCertificate(current);
            dataProtection.UnprotectKeysWithAnyCertificate([current, .. previous]);
        }
        else if (MustEncrypt(builder.Environment) && !options.AllowUnencryptedKeys)
        {
            throw new InvalidOperationException(
                "DataProtection:Certificate is not set. Outside Development the keys that sign tokens and cookies are encrypted with a certificate; " +
                "make one with bash scripts/dataprotection-certificate.sh and set it (see docs/account-security.md), " +
                "or set DataProtection:AllowUnencryptedKeys to true to run without one.");
        }

        return builder;
    }

    /// <summary>Development and the tests keep plain keys; every other environment needs a certificate.</summary>
    internal static bool MustEncrypt(IHostEnvironment environment) =>
        !environment.IsDevelopment() && !environment.IsEnvironment("Testing");

    /// <summary>A certificate with its private key from PEM text, or from base64 of that text.</summary>
    internal static X509Certificate2 Load(string value, string setting)
    {
        var pem = value.TrimStart();
        if (!pem.StartsWith("-----BEGIN", StringComparison.Ordinal))
        {
            try
            {
                pem = Encoding.UTF8.GetString(Convert.FromBase64String(value.Trim()));
            }
            catch (FormatException exception)
            {
                throw new InvalidOperationException($"{setting} is neither PEM nor base64.", exception);
            }
        }

        X509Certificate2 certificate;
        try
        {
            // One text holds both parts: the certificate block and the private key block.
            certificate = X509Certificate2.CreateFromPem(pem, pem);
        }
        catch (Exception exception) when (exception is ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            throw new InvalidOperationException($"{setting} must hold a PEM certificate and its unencrypted private key.", exception);
        }

        if (OperatingSystem.IsWindows())
        {
            // Windows cannot decrypt with a key that only lives in memory; reload it as an exportable PKCS#12.
            using var inMemory = certificate;
            certificate = X509CertificateLoader.LoadPkcs12(inMemory.Export(X509ContentType.Pkcs12), password: null);
        }

        return certificate;
    }
}
