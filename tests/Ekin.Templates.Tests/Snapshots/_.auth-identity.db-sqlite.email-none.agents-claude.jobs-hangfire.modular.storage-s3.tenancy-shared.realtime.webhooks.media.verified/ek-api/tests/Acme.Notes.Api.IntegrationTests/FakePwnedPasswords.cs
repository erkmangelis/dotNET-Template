using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>Plays the Have I Been Pwned range API: <see cref="Breached"/> are in it, every other password is not.</summary>
internal sealed class FakePwnedPasswords : HttpMessageHandler
{
    public const string Breached = "Password-123456";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var prefix = request.RequestUri!.AbsolutePath.Split('/')[^1];
        var hash = Hash(Breached);
        var lines = new StringBuilder("0018A45C4D1DEF81644B54AB7F969B88D65:0\r\n");
        if (hash.StartsWith(prefix, StringComparison.Ordinal))
        {
            lines.Append(hash[5..]).Append(":52579\r\n");
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(lines.ToString()) });
    }

#pragma warning disable CA5350 // The range API's own hash.
    private static string Hash(string password) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
}
