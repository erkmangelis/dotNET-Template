using System.Security.Claims;

namespace MyProject.Api.Common;

/// <summary>Who is making the current change: the signed-in user's id, or null outside a request (startup, background work).</summary>
internal interface ICurrentActor
{
    string? Id { get; }
#if (UseImpersonation)

    /// <summary>The admin behind a support session acting as <see cref="Id"/>, or null.</summary>
    string? ImpersonatorId { get; }
#endif
}

internal sealed class HttpCurrentActor(IHttpContextAccessor accessor) : ICurrentActor
{
    public string? Id => accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
#if (UseImpersonation)

    public string? ImpersonatorId => accessor.HttpContext?.User.FindFirstValue(Impersonation.ImpersonatorClaim);
#endif
}
