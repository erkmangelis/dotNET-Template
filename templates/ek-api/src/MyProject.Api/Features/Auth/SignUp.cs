using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity.Data;
#if (UseTenancy)
using Microsoft.EntityFrameworkCore;
#endif
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Auth;

/// <summary>Who may make an account by themselves.</summary>
internal enum SignUpMode
{
    /// <summary>Anyone, with <c>POST /v1/auth/register</c> or a first external sign-in.</summary>
    Open,
#if (UseTenancy)

    /// <summary>Only an email an organization invited and that has not accepted yet.</summary>
    InviteOnly,
#endif

    /// <summary>Nobody: admins add people with <c>POST /v1/admin/users</c>.</summary>
    Closed,
}

/// <summary>The <c>SignUp</c> settings.</summary>
internal sealed class SignUpOptions
{
    public const string SectionName = "SignUp";

    public SignUpMode Mode { get; set; } = SignUpMode.Open;
}

/// <summary>
/// Decides whether an email may make an account by itself, for registration and for a first
/// external sign-in alike. Accounts that admins add (<see cref="UserAdminEndpoints"/>) never ask.
/// </summary>
#if (UseTenancy)
internal sealed class SignUpPolicy(IOptions<SignUpOptions> options, AppDbContext db, TimeProvider time)
#else
internal sealed class SignUpPolicy(IOptions<SignUpOptions> options)
#endif
{
#if (UseTenancy)
    public async Task<bool> AllowsAsync(string? email, CancellationToken cancellationToken)
    {
        switch (options.Value.Mode)
        {
            case SignUpMode.Open:
                return true;
            case SignUpMode.InviteOnly when !string.IsNullOrWhiteSpace(email):
                var normalized = email.Trim().ToUpperInvariant();
                var now = time.GetUtcNow();
                return await db.Invitations.AnyAsync(
                    invitation => invitation.NormalizedEmail == normalized && invitation.AcceptedAt == null && invitation.ExpiresAt > now,
                    cancellationToken);
            default:
                return false;
        }
    }
#else
    public Task<bool> AllowsAsync(string? email, CancellationToken cancellationToken)
    {
        _ = (email, cancellationToken); // InviteOnly needs organizations' invitations; here it is open or closed.
        return Task.FromResult(options.Value.Mode == SignUpMode.Open);
    }
#endif

    public static ProblemHttpResult Refused() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Sign-up is closed",
            detail: "This app does not take new accounts by themselves. Ask its admins to add you or to invite you.",
            extensions: new Dictionary<string, object?> { ["code"] = "sign_up_closed" });
}

internal static class SignUpSetup
{
    public static IServiceCollection AddSignUp(this IServiceCollection services)
    {
        services.AddOptions<SignUpOptions>()
            .BindConfiguration(SignUpOptions.SectionName)
            .Validate(options => Enum.IsDefined(options.Mode), "SignUp:Mode must be one of: " + string.Join(", ", Enum.GetNames<SignUpMode>()) + ".")
            .ValidateOnStart();
        services.AddScoped<SignUpPolicy>();
        return services;
    }

    /// <summary>Refuses <c>POST /register</c> in Identity's endpoints when <see cref="SignUpPolicy"/> says no.</summary>
    public static TBuilder RequireSignUpAllowed<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            context.Arguments.OfType<RegisterRequest>().FirstOrDefault() is not { } register
            || await context.HttpContext.RequestServices.GetRequiredService<SignUpPolicy>().AllowsAsync(register.Email, context.HttpContext.RequestAborted)
                ? await next(context)
                : SignUpPolicy.Refused());
}
