using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Auth;

public sealed record StartImpersonationRequest
{
    /// <summary>The user to sign in as.</summary>
    [Required]
    [StringLength(450, MinimumLength = 1)]
    public string UserId { get; init; } = string.Empty;

    /// <summary>Why, such as a support ticket number. Kept with the session for audits.</summary>
    [Required]
    [StringLength(ImpersonationSession.ReasonMaxLength, MinimumLength = 3)]
    public string Reason { get; init; } = string.Empty;

    /// <summary>How long the session lasts, at most an hour.</summary>
    [Range(1, 60)]
    public int Minutes { get; init; } = 30;
}

/// <summary>A bearer token that acts as the user until <paramref name="ExpiresAt"/> or until the session ends. It cannot be refreshed.</summary>
public sealed record ImpersonationResponse(Guid SessionId, string TokenType, string AccessToken, long ExpiresIn, DateTimeOffset ExpiresAt);

public sealed record ImpersonationSessionResponse(
    Guid Id,
    string AdminId,
    string UserId,
    string Reason,
    DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? EndedAt,
    string? EndedBy);

/// <summary>
/// A platform admin acting as a user, for support. The admin gets a short-lived token for the user,
/// marked with who is behind it; every change made with it records the admin as the impersonator.
/// </summary>
internal sealed class ImpersonationSession : IAudited
{
    public const int ReasonMaxLength = 500;

    public Guid Id { get; init; }

    public required string AdminId { get; init; }

    public required string UserId { get; init; }

    public required string Reason { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? EndedAt { get; set; }

    public string? EndedBy { get; set; }

    public bool IsActive(DateTimeOffset now) => EndedAt is null && ExpiresAt > now;
}

internal sealed class ImpersonationSessionConfiguration : IEntityTypeConfiguration<ImpersonationSession>
{
    public void Configure(EntityTypeBuilder<ImpersonationSession> builder)
    {
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.AdminId).HasMaxLength(450);
        builder.Property(session => session.UserId).HasMaxLength(450);
        builder.Property(session => session.Reason).HasMaxLength(ImpersonationSession.ReasonMaxLength);
        builder.Property(session => session.EndedBy).HasMaxLength(450);
        builder.HasIndex(session => session.StartedAt);
    }
}

/// <summary>Marks endpoints a support session must not use: credentials, invitations, settings that grant access.</summary>
internal sealed class NotWhileImpersonatingMetadata
{
    public static readonly NotWhileImpersonatingMetadata Instance = new();
}

/// <summary>Support sessions: start and end them, and check every request made with one. See docs/tenancy.md.</summary>
internal static partial class Impersonation
{
    /// <summary>The id of the admin behind a support session's token.</summary>
    public const string ImpersonatorClaim = "impersonator";

    /// <summary>The <see cref="ImpersonationSession"/> a token belongs to.</summary>
    public const string SessionClaim = "impersonation_session";

    public static bool IsImpersonating(ClaimsPrincipal user) => user.HasClaim(claim => claim.Type == SessionClaim);

    public static string? ImpersonatorId(ClaimsPrincipal user) => user.FindFirstValue(ImpersonatorClaim);

    /// <summary>Refuses the endpoints to support sessions with 403. Add it to anything that changes credentials or who can get in.</summary>
    public static TBuilder NotWhileImpersonating<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(NotWhileImpersonatingMetadata.Instance);

    /// <summary>
    /// After authorization, which may authenticate again for a policy: a token whose session ended or
    /// expired gets 401, and endpoints marked <see cref="NotWhileImpersonating"/> get 403.
    /// </summary>
    public static IApplicationBuilder UseImpersonationChecks(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.User.FindFirstValue(SessionClaim) is not { } sessionClaim)
        {
            await next(context);
            return;
        }

        var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var db = context.RequestServices.GetRequiredService<AppDbContext>();
        var active = Guid.TryParse(sessionClaim, out var sessionId)
            && await db.ImpersonationSessions.AnyAsync(session => session.Id == sessionId && session.EndedAt == null && session.ExpiresAt > now, context.RequestAborted);
        if (!active)
        {
            await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, "Support session ended", "This support session has ended or expired.");
            return;
        }

        if (context.GetEndpoint()?.Metadata.GetMetadata<NotWhileImpersonatingMetadata>() is not null)
        {
            await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "Not during a support session", "A support session cannot do this. Ask the user to do it.");
            return;
        }

        await next(context);
    });

    public static RouteGroupBuilder MapImpersonationAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        var sessions = admin.MapGroup("/impersonation");
        sessions.MapPost("/", StartAsync)
            .RequirePermission(Permissions.UsersImpersonate)
            .NotWhileImpersonating()
            .WithName("StartImpersonation")
            .WithSummary("Get a short-lived token that acts as a user, for support");
        sessions.MapGet("/", ListAsync)
            .RequirePermission(Permissions.AuditRead)
            .WithName("ListImpersonations")
            .WithSummary("List support sessions, newest first");
        sessions.MapDelete("/{id:guid}", EndAsync)
            .RequirePermission(Permissions.UsersImpersonate)
            .WithName("EndImpersonation")
            .WithSummary("End a support session; its token stops working at once");

        return sessions;
    }

    private static async Task<Results<Ok<ImpersonationResponse>, NotFound, ProblemHttpResult>> StartAsync(
        StartImpersonationRequest request,
        ClaimsPrincipal admin,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        IOptionsMonitor<BearerTokenOptions> bearer,
        AppDbContext db,
        TimeProvider time,
        ILogger<ImpersonationSession> logger,
        CancellationToken cancellationToken)
    {
        var adminId = admin.GetUserId();
        if (string.Equals(adminId, request.UserId, StringComparison.Ordinal))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Cannot impersonate yourself", detail: "Pick another user.");
        }

        var user = await users.FindByIdAsync(request.UserId);
        if (user is null)
        {
            return TypedResults.NotFound();
        }

        // Acting as another admin or auditor would turn one admin's access into theirs.
        if ((await users.GetRolesAsync(user)).Count > 0)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Staff cannot be impersonated", detail: "Users with a platform role cannot be impersonated.");
        }

        var now = time.GetUtcNow();
        var session = new ImpersonationSession
        {
            Id = Guid.CreateVersion7(now),
            AdminId = adminId,
            UserId = user.Id,
            Reason = request.Reason.Trim(),
            StartedAt = now,
            ExpiresAt = now.AddMinutes(request.Minutes),
        };
        db.ImpersonationSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);

        // The user's own claims, plus who is behind them. Issued here rather than through sign-in, so
        // the token gets the session's lifetime and no refresh token: a refresh would drop the marks.
        var principal = await signIn.CreateUserPrincipalAsync(user);
        var identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaim(new Claim(ImpersonatorClaim, adminId));
        identity.AddClaim(new Claim(SessionClaim, session.Id.ToString()));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { ExpiresUtc = session.ExpiresAt }, $"{IdentityConstants.BearerScheme}:AccessToken");
        var token = bearer.Get(IdentityConstants.BearerScheme).BearerTokenProtector.Protect(ticket);

        LogStarted(logger, adminId, user.Id, session.Id);
        return TypedResults.Ok(new ImpersonationResponse(session.Id, "Bearer", token, (long)(session.ExpiresAt - now).TotalSeconds, session.ExpiresAt));
    }

    private static async Task<Ok<PagedResult<ImpersonationSessionResponse>>> ListAsync(
        AppDbContext db,
        CancellationToken cancellationToken,
        string? userId = null,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
        var sessions = db.ImpersonationSessions.AsNoTracking();
        if (userId is not null)
        {
            sessions = sessions.Where(session => session.UserId == userId || session.AdminId == userId);
        }

        var total = await sessions.LongCountAsync(cancellationToken);
        var items = await sessions
            .OrderByDescending(session => session.StartedAt).ThenByDescending(session => session.Id)
            .Skip(Paging.Skip(page, pageSize))
            .Take(pageSize)
            .Select(session => new ImpersonationSessionResponse(
                session.Id, session.AdminId, session.UserId, session.Reason, session.StartedAt, session.ExpiresAt, session.EndedAt, session.EndedBy))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new PagedResult<ImpersonationSessionResponse>(items, page, pageSize, total));
    }

    private static async Task<Results<NoContent, NotFound>> EndAsync(
        Guid id,
        ClaimsPrincipal admin,
        AppDbContext db,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var session = await db.ImpersonationSessions.FirstOrDefaultAsync(session => session.Id == id, cancellationToken);
        if (session is null)
        {
            return TypedResults.NotFound();
        }

        var now = time.GetUtcNow();
        if (session.IsActive(now))
        {
            session.EndedAt = now;
            session.EndedBy = admin.GetUserId();
            await db.SaveChangesAsync(cancellationToken);
        }

        return TypedResults.NoContent();
    }

    private static Task WriteProblemAsync(HttpContext context, int status, string title, string detail)
    {
        context.Response.StatusCode = status;
        return context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = status, Title = title, Detail = detail },
        }).AsTask();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin {AdminId} started support session {SessionId} as user {UserId}")]
    private static partial void LogStarted(ILogger logger, string adminId, string userId, Guid sessionId);
}
