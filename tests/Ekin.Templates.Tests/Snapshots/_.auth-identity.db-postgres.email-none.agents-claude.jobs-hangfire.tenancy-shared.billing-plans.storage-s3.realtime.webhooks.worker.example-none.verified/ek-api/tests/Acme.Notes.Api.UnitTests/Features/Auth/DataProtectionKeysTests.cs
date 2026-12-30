using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;

namespace Acme.Notes.Api.UnitTests.Features.Auth;

public sealed class DataProtectionKeysTests
{
    [Fact]
    public void A_certificate_loads_from_pem_and_from_base64_pem()
    {
        var pem = NewCertificatePem();

        using var fromPem = DataProtectionKeys.Load(pem, "test");
        using var fromBase64 = DataProtectionKeys.Load(Convert.ToBase64String(Encoding.UTF8.GetBytes(pem)), "test");

        Assert.True(fromPem.HasPrivateKey);
        Assert.Equal(fromPem.Thumbprint, fromBase64.Thumbprint);
    }

    [Fact]
    public void A_certificate_without_its_private_key_is_refused()
    {
        var certificateOnly = NewCertificatePem().Split("-----BEGIN PRIVATE KEY-----")[0];

        Assert.Throws<InvalidOperationException>(() => DataProtectionKeys.Load(certificateOnly, "test"));
    }

    [Fact]
    public void Keys_written_with_the_certificate_are_encrypted_and_still_work()
    {
        using var certificate = DataProtectionKeys.Load(NewCertificatePem(), "test");
        var folder = Directory.CreateTempSubdirectory("dp-keys-");
        try
        {
            var provider = DataProtectionProvider.Create(folder, builder => builder.ProtectKeysWithCertificate(certificate).UnprotectKeysWithAnyCertificate(certificate));
            var protector = provider.CreateProtector("test");

            var token = protector.Protect("signed-in");

            var keyXml = File.ReadAllText(Assert.Single(folder.GetFiles("key-*.xml")).FullName);
            Assert.Contains("EncryptedData", keyXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<masterKey", keyXml, StringComparison.Ordinal);
            Assert.Equal("signed-in", protector.Unprotect(token));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    [InlineData("Staging", true)]
    [InlineData("Production", true)]
    public void Only_development_and_tests_may_keep_plain_keys(string environment, bool mustEncrypt)
    {
        IHostEnvironment host = new HostingEnvironment { EnvironmentName = environment };

        Assert.Equal(mustEncrypt, DataProtectionKeys.MustEncrypt(host));
    }

    private static string NewCertificatePem()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test Data Protection", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem();
    }
}
