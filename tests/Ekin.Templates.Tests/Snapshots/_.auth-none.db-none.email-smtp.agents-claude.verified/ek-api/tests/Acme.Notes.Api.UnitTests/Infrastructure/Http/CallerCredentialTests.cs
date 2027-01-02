using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Acme.Notes.Api.UnitTests.Infrastructure.Http;

public sealed class CallerCredentialTests
{
    [Fact]
    public void A_credential_that_is_not_a_person_has_its_own_budget_before_its_owner()
    {
        var context = Context(new Claim(ClaimTypes.NameIdentifier, "user-1"), new Claim(CallerCredential.ClaimType, "key:42"));

        Assert.Equal("credential:key:42", CallerCredential.PartitionKey(context));
    }

    [Fact]
    public void A_signed_in_person_is_limited_by_account_and_a_stranger_by_address()
    {
        Assert.Equal("user:user-1", CallerCredential.PartitionKey(Context(new Claim(ClaimTypes.NameIdentifier, "user-1"))));
        Assert.Equal("ip:203.0.113.7", CallerCredential.PartitionKey(Context()));
    }

    private static DefaultHttpContext Context(params Claim[] claims)
    {
        // With no claims the caller is not signed in: no authentication type.
        var context = new DefaultHttpContext { User = new ClaimsPrincipal([new(claims, claims.Length == 0 ? null : "test")]) };
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        return context;
    }
}
