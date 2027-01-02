using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Tenancy;

public sealed record OrganizationRequest
{
    [Required]
    [StringLength(Organization.NameMaxLength, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;
}

public sealed record ChangeRoleRequest : IValidatableObject
{
    [Required]
    public string Role { get; init; } = string.Empty;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        OrganizationRoles.IsValid(Role) ? [] : [new ValidationResult($"Role must be one of: {string.Join(", ", OrganizationRoles.All)}.", [nameof(Role)])];
}

public sealed record InviteRequest : IValidatableObject
{
    [Required]
    [EmailAddress]
    [StringLength(Invitation.EmailMaxLength)]
    public string Email { get; init; } = string.Empty;

    public string Role { get; init; } = OrganizationRoles.Member;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        OrganizationRoles.IsValid(Role) ? [] : [new ValidationResult($"Role must be one of: {string.Join(", ", OrganizationRoles.All)}.", [nameof(Role)])];
}

/// <summary>An organization's settings. Leave a value out (null) for the default.</summary>
public sealed record OrganizationSettingsRequest : IValidatableObject
{
    /// <summary>The language of responses to requests that send no Accept-Language, such as "tr". One the API speaks.</summary>
    [StringLength(OrganizationSettings.LanguageMaxLength)]
    public string? Language { get; init; }

    /// <summary>An IANA time zone such as "Europe/Istanbul".</summary>
    [StringLength(OrganizationSettings.TimeZoneMaxLength)]
    public string? TimeZone { get; init; }
#if (UseImpersonation)

    /// <summary>Whether platform support may work in this organization while signed in as one of its members.</summary>
    public bool AllowSupportAccess { get; init; } = true;
#endif

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // The language is checked against the configured ones in the endpoint. IANA names only: Windows names such as "Turkey Standard Time" also resolve on Windows, but mean nothing to clients.
        if (TimeZone is not null && (!TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out var zone) || !zone.HasIanaId))
        {
            yield return new ValidationResult("TimeZone must be an IANA time zone such as Europe/Istanbul.", [nameof(TimeZone)]);
        }
    }
}

public sealed record AcceptInvitationRequest
{
    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string Token { get; init; } = string.Empty;
}

/// <summary>An organization as one of its members sees it.</summary>
/// <param name="Id">Send it in the X-Organization-Id header to work in this organization.</param>
/// <param name="Name">The organization's name.</param>
/// <param name="Role">The caller's role in it.</param>
/// <param name="Personal">Whether it is the caller's personal organization, used when a request names none.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="Suspended">A platform admin suspended it: its data endpoints answer 403, but it can still be exported.</param>
/// <param name="DeletionScheduledFor">When it is erased, unless an owner cancels the deletion first; null when none is pending.</param>
public sealed record OrganizationResponse(Guid Id, string Name, string Role, bool Personal, DateTimeOffset CreatedAt, bool Suspended, DateTimeOffset? DeletionScheduledFor);

/// <summary>A member of an organization.</summary>
/// <param name="UserId">The account's id.</param>
/// <param name="Role">One of owner, admin and member.</param>
/// <param name="JoinedAt">When they joined.</param>
/// <param name="Email">The account's email, where the app knows it.</param>
/// <param name="DisplayName">The name in their profile, if they set one.</param>
public sealed record MemberResponse(string UserId, string Role, DateTimeOffset JoinedAt, string? Email = null, string? DisplayName = null);

public sealed record InvitationResponse(Guid Id, string Email, string Role, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>The new invitation, with its token shown this once. Pass the token to the person invited.</summary>
public sealed record CreatedInvitationResponse(string Token, InvitationResponse Invitation);

#if (UseImpersonation)
/// <param name="Language">The language of responses to requests that send no Accept-Language; null for the app's default.</param>
/// <param name="TimeZone">The organization's IANA time zone; null for UTC.</param>
/// <param name="AllowSupportAccess">Whether platform support may work in the organization while signed in as a member.</param>
public sealed record OrganizationSettingsResponse(string? Language, string? TimeZone, bool AllowSupportAccess);
#else
/// <param name="Language">The language of responses to requests that send no Accept-Language; null for the app's default.</param>
/// <param name="TimeZone">The organization's IANA time zone; null for UTC.</param>
public sealed record OrganizationSettingsResponse(string? Language, string? TimeZone);
#endif

/// <summary>
/// The organization a request works in: the one named in <c>X-Organization-Id</c>, or the caller's
/// personal one, which the first such request makes.
/// </summary>
public sealed record CurrentOrganizationResponse(Guid Id, string Role, string? Language, string? TimeZone);

/// <summary>Any organization, for platform admins: who owns it and how big it is.</summary>
public sealed record OrganizationSummary(Guid Id, string Name, bool Personal, int Members, DateTimeOffset CreatedAt, bool Suspended, DateTimeOffset? DeletionScheduledFor);

/// <summary>
/// Organizations, their members and invitations. Any member may read an organization; owners and admins
/// manage it. Another organization answers 404, so ids reveal nothing to people outside it.
/// </summary>
internal static class OrganizationEndpoints
{
    /// <summary>How long an invitation can be accepted.</summary>
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    public static IServiceCollection AddTenancy(this IServiceCollection services)
    {
        services.AddScoped<OrganizationDirectory>();
        return services;
    }

    public static RouteGroupBuilder MapOrganizationEndpoints(this IEndpointRouteBuilder routes)
    {
        var organizations = routes.MapGroup("/organizations").WithTags("Organizations").RequireAuthorization();

        organizations.MapGet("/", ListAsync).WithName("ListOrganizations").WithSummary("List the organizations you belong to");
        organizations.MapGet("/current", Current).RequireOrganization()
            .WithName("GetCurrentOrganization").WithSummary("The organization this request works in, and your role in it");
        organizations.MapPost("/", CreateAsync).WithName("CreateOrganization").WithSummary("Create an organization; you become its owner");
        organizations.MapGet("/{id:guid}", GetAsync).WithName("GetOrganization").WithSummary("Get an organization you belong to");
        organizations.MapPut("/{id:guid}", RenameAsync).WithName("RenameOrganization").WithSummary("Rename an organization (owners and admins)");
        organizations.MapGet("/{id:guid}/settings", GetSettingsAsync).WithName("GetOrganizationSettings").WithSummary("Get an organization's settings");
#if (UseImpersonation)
        // Support signed in as a member must not grant itself access.
        organizations.MapPut("/{id:guid}/settings", UpdateSettingsAsync).NotWhileImpersonating()
            .WithName("UpdateOrganizationSettings").WithSummary("Change an organization's settings (owners and admins)");
#else
        organizations.MapPut("/{id:guid}/settings", UpdateSettingsAsync).WithName("UpdateOrganizationSettings").WithSummary("Change an organization's settings (owners and admins)");
#endif
        organizations.MapGet("/{id:guid}/members", ListMembersAsync).WithName("ListMembers").WithSummary("List an organization's members");
        organizations.MapPut("/{id:guid}/members/{userId}", ChangeRoleAsync).WithName("ChangeMemberRole").WithSummary("Change a member's role (owners and admins)");
        organizations.MapDelete("/{id:guid}/members/{userId}", RemoveMemberAsync).WithName("RemoveMember").WithSummary("Remove a member, or leave the organization yourself");
        organizations.MapPost("/{id:guid}/invitations", InviteAsync).WithName("InviteMember").WithSummary("Invite someone by email (owners and admins)");
        organizations.MapGet("/{id:guid}/invitations", ListInvitationsAsync).WithName("ListInvitations").WithSummary("List pending invitations (owners and admins)");
        organizations.MapDelete("/{id:guid}/invitations/{invitationId:guid}", RevokeInvitationAsync).WithName("RevokeInvitation").WithSummary("Withdraw an invitation (owners and admins)");
        organizations.MapOrganizationAuditEndpoint();

        var invitations = routes.MapGroup("/invitations").WithTags("Organizations").RequireAuthorization();
#if (UseImpersonation)
        invitations.MapPost("/accept", AcceptAsync).NotWhileImpersonating().WithName("AcceptInvitation").WithSummary("Join an organization with an invitation sent to your email");
        invitations.MapPost("/claim", ClaimAsync).NotWhileImpersonating().WithName("ClaimInvitations").WithSummary("Join every organization that invited your verified email");
#else
        invitations.MapPost("/accept", AcceptAsync).WithName("AcceptInvitation").WithSummary("Join an organization with an invitation sent to your email");
        invitations.MapPost("/claim", ClaimAsync).WithName("ClaimInvitations").WithSummary("Join every organization that invited your verified email");
#endif

        return organizations;
    }

    /// <summary>Every organization, for roles with <see cref="Permissions.OrganizationsRead"/>.</summary>
    public static RouteGroupBuilder MapOrganizationAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        var organizations = admin.MapGroup("/organizations");
        organizations.MapGet("/", ListAllAsync)
            .RequirePermission(Permissions.OrganizationsRead)
            .WithName("ListAllOrganizations")
            .WithSummary("List every organization, newest first");
        organizations.MapTenantAdminEndpoints();
#if (UseTenantDatabases)
        organizations.MapGet("/databases", ListDatabasesAsync)
            .RequirePermission(Permissions.OrganizationsRead)
            .WithName("ListOrganizationDatabases")
            .WithSummary("List organizations' own databases and their pending migrations");
        organizations.MapPost("/databases/migrate", MigrateDatabasesAsync)
            .RequirePermission(Permissions.OrganizationDatabasesManage)
            .WithName("MigrateOrganizationDatabases")
            .WithSummary("Apply pending migrations to every organization's own database");
#endif

        return organizations;
    }

    private static async Task<Ok<OrganizationResponse[]>> ListAsync(ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var organizations = await db.Memberships.AsNoTracking()
            .Where(membership => membership.UserId == userId)
            .Join(db.Organizations, membership => membership.OrganizationId, organization => organization.Id, (membership, organization) => new { organization, membership.Role })
            .OrderBy(row => row.organization.Name).ThenBy(row => row.organization.Id)
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(organizations.Select(row => Response(row.organization, row.Role, userId)).ToArray());
    }

#if (UseTenantDatabases)
    /// <summary>
    /// Makes the organization's database first, then the organization: a failure leaves at most an
    /// empty database no organization points to, never an organization without its database.
    /// </summary>
    private static async Task<Created<OrganizationResponse>> CreateAsync(
        OrganizationRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        TenantDatabases databases,
        TimeProvider time,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        var organization = new Organization { Id = id, Name = request.Name.Trim(), DatabaseName = databases.NameFor(id) };
        await databases.MigrateAsync(new TenantDatabase(organization.DatabaseName), cancellationToken);
#else
    private static async Task<Created<OrganizationResponse>> CreateAsync(
        OrganizationRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        TimeProvider time,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow();
        var organization = new Organization { Id = Guid.CreateVersion7(now), Name = request.Name.Trim() };
#endif
        db.Organizations.Add(organization);
        db.Memberships.Add(new Membership { OrganizationId = organization.Id, UserId = userId, Role = OrganizationRoles.Owner, JoinedAt = now });
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Created(ApiVersions.PathFor(http, $"organizations/{organization.Id}"), Response(organization, OrganizationRoles.Owner, userId));
    }

    // Read from the request's tenant context, not the database: with a database per organization the
    // scope already talks to the organization's own database, where the organizations table is not.
    private static Ok<CurrentOrganizationResponse> Current(ITenantContext tenant) =>
        TypedResults.Ok(new CurrentOrganizationResponse(
            tenant.OrganizationId!.Value, tenant.Role!, tenant.Settings.Language, tenant.Settings.TimeZone));

    private static async Task<Results<Ok<OrganizationResponse>, NotFound>> GetAsync(
        Guid id,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        if (await directory.FindMembershipAsync(id, userId, cancellationToken) is not { } membership)
        {
            return TypedResults.NotFound();
        }

        var organization = await db.Organizations.AsNoTracking().SingleAsync(organization => organization.Id == id, cancellationToken);
        return TypedResults.Ok(Response(organization, membership.Role, userId));
    }

    private static async Task<Results<Ok<OrganizationResponse>, NotFound, ProblemHttpResult>> RenameAsync(
        Guid id,
        OrganizationRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var membership = await directory.FindMembershipAsync(id, userId, cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (!OrganizationRoles.CanManage(membership.Role))
        {
            return OwnersAndAdminsOnly();
        }

        var organization = await db.Organizations.SingleAsync(organization => organization.Id == id, cancellationToken);
        organization.Name = request.Name.Trim();
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(Response(organization, membership.Role, userId));
    }

    private static async Task<Results<Ok<OrganizationSettingsResponse>, NotFound>> GetSettingsAsync(
        Guid id,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        if (await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken) is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(SettingsResponse(await directory.SettingsAsync(id, cancellationToken)));
    }

    private static async Task<Results<Ok<OrganizationSettingsResponse>, NotFound, ProblemHttpResult, ValidationProblem>> UpdateSettingsAsync(
        Guid id,
        OrganizationSettingsRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        IOptions<LocalizationSettings> localization,
        CancellationToken cancellationToken)
    {
        var languages = localization.Value.Languages;
        if (request.Language is not null && !languages.Contains(request.Language, StringComparer.OrdinalIgnoreCase))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [nameof(request.Language)] = [$"Language must be one of: {string.Join(", ", languages)}."],
            });
        }

        var membership = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (!OrganizationRoles.CanManage(membership.Role))
        {
            return OwnersAndAdminsOnly();
        }

        var settings = await db.OrganizationSettings.FirstOrDefaultAsync(settings => settings.OrganizationId == id, cancellationToken);
        if (settings is null)
        {
            settings = new OrganizationSettings { OrganizationId = id };
            db.OrganizationSettings.Add(settings);
        }

        settings.Language = request.Language?.ToLowerInvariant();
        settings.TimeZone = request.TimeZone;
#if (UseImpersonation)
        settings.AllowSupportAccess = request.AllowSupportAccess;
#endif
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            // Two first saves at once: the other one made the row. Saving again would overwrite it, so ask.
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Settings changed", detail: "Someone changed these settings at the same time. Read them and try again.");
        }

        return TypedResults.Ok(SettingsResponse(TenantSettings.From(settings)));
    }

    private static async Task<Results<Ok<MemberResponse[]>, NotFound>> ListMembersAsync(
        Guid id,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        if (await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken) is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(await OrganizationDirectory.MembersAsync(db, id, cancellationToken));
    }

    private static async Task<Results<Ok<MemberResponse>, NotFound, ProblemHttpResult>> ChangeRoleAsync(
        Guid id,
        string userId,
        ChangeRoleRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        var caller = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (caller is null)
        {
            return TypedResults.NotFound();
        }

        if (!OrganizationRoles.CanManage(caller.Role))
        {
            return OwnersAndAdminsOnly();
        }

        var member = await db.Memberships.FirstOrDefaultAsync(membership => membership.OrganizationId == id && membership.UserId == userId, cancellationToken);
        if (member is null)
        {
            return TypedResults.NotFound();
        }

        // Only an owner may make someone an owner, or change an owner's role.
        if ((request.Role == OrganizationRoles.Owner || member.Role == OrganizationRoles.Owner) && caller.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        if (member.Role == OrganizationRoles.Owner && request.Role != OrganizationRoles.Owner && await IsLastOwnerAsync(db, id, cancellationToken))
        {
            return LastOwner();
        }

        member.Role = request.Role;
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new MemberResponse(member.UserId, member.Role, member.JoinedAt));
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> RemoveMemberAsync(
        Guid id,
        string userId,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        var callerId = user.GetUserId();
        var caller = await directory.FindMembershipAsync(id, callerId, cancellationToken);
        if (caller is null)
        {
            return TypedResults.NotFound();
        }

        var leaving = string.Equals(callerId, userId, StringComparison.Ordinal);
        if (!leaving && !OrganizationRoles.CanManage(caller.Role))
        {
            return OwnersAndAdminsOnly();
        }

        var member = await db.Memberships.FirstOrDefaultAsync(membership => membership.OrganizationId == id && membership.UserId == userId, cancellationToken);
        if (member is null)
        {
            return TypedResults.NotFound();
        }

        if (!leaving && member.Role == OrganizationRoles.Owner && caller.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        if (member.Role == OrganizationRoles.Owner && await IsLastOwnerAsync(db, id, cancellationToken))
        {
            return LastOwner();
        }

        db.Memberships.Remove(member);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Created<CreatedInvitationResponse>, NotFound, ProblemHttpResult>> InviteAsync(
        Guid id,
        InviteRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        TimeProvider time,
        HttpContext http,
#if (UseSmtp)
        EmailTemplates emails,
        IEmailTransport transport,
#endif
#if (UseBilling)
        Entitlements entitlements,
#endif
        CancellationToken cancellationToken)
    {
        var callerId = user.GetUserId();
        var caller = await directory.FindMembershipAsync(id, callerId, cancellationToken);
        if (caller is null)
        {
            return TypedResults.NotFound();
        }

        if (!OrganizationRoles.CanManage(caller.Role))
        {
            return OwnersAndAdminsOnly();
        }

        if (request.Role == OrganizationRoles.Owner && caller.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        var now = time.GetUtcNow();
#if (UseBilling)
        // Open invitations hold a seat, so inviting cannot run past the plan before anyone accepts.
        // Held until the invitation is saved, so two invitations at once cannot both take the last seat.
        await using var seat = await entitlements.TryUseCountedAsync(Meters.Members, 1, cancellationToken, id);
        if (!seat.Allowed)
        {
            return PlanProblems.LimitReached(Meters.Members, seat.Limit);
        }

#endif
        var (token, hash) = InvitationTokens.Generate();
        var email = request.Email.Trim();
        var invitation = new Invitation
        {
            Id = Guid.CreateVersion7(now),
            OrganizationId = id,
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            Role = request.Role,
            TokenHash = hash,
            InvitedBy = callerId,
            CreatedAt = now,
            ExpiresAt = now + InvitationLifetime,
        };
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(cancellationToken);
#if (UseSmtp)

        var organization = await db.Organizations.AsNoTracking().SingleAsync(organization => organization.Id == id, cancellationToken);
        await transport.SendAsync(emails.Invitation(email, organization.Name, token), cancellationToken);
#endif

        return TypedResults.Created(
            ApiVersions.PathFor(http, $"organizations/{id}/invitations/{invitation.Id}"),
            new CreatedInvitationResponse(token, InvitationResponseFrom(invitation)));
    }

    private static async Task<Results<Ok<InvitationResponse[]>, NotFound, ProblemHttpResult>> ListInvitationsAsync(
        Guid id,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var caller = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (caller is null)
        {
            return TypedResults.NotFound();
        }

        if (!OrganizationRoles.CanManage(caller.Role))
        {
            return OwnersAndAdminsOnly();
        }

        var now = time.GetUtcNow();
        var invitations = await db.Invitations.AsNoTracking()
            .Where(invitation => invitation.OrganizationId == id && invitation.AcceptedAt == null && invitation.ExpiresAt > now)
            .OrderBy(invitation => invitation.CreatedAt)
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(invitations.Select(InvitationResponseFrom).ToArray());
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> RevokeInvitationAsync(
        Guid id,
        Guid invitationId,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        var caller = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (caller is null)
        {
            return TypedResults.NotFound();
        }

        if (!OrganizationRoles.CanManage(caller.Role))
        {
            return OwnersAndAdminsOnly();
        }

        var deleted = await db.Invitations
            .Where(invitation => invitation.Id == invitationId && invitation.OrganizationId == id && invitation.AcceptedAt == null)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    private static async Task<Results<Ok<OrganizationResponse>, NotFound, ProblemHttpResult>> AcceptAsync(
        AcceptInvitationRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        TimeProvider time,
#if (UseBilling)
        Entitlements entitlements,
#endif
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var now = time.GetUtcNow();
        var hash = InvitationTokens.Hash(request.Token.Trim());
        var invitation = await db.Invitations.FirstOrDefaultAsync(invitation => invitation.TokenHash == hash, cancellationToken);
        if (invitation is null || !invitation.IsPending(now))
        {
            return TypedResults.NotFound();
        }

        // The token alone is not enough: it must reach the account it was sent to.
        var email = await VerifiedEmailAsync(user, db, cancellationToken);
        if (email is null || !string.Equals(email.ToUpperInvariant(), invitation.NormalizedEmail, StringComparison.Ordinal))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Invitation for another email",
                detail: "This invitation was sent to another email address. Sign in with that account to accept it.");
        }

        if (await db.Memberships.AnyAsync(membership => membership.OrganizationId == invitation.OrganizationId && membership.UserId == userId, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Already a member", detail: "You are already a member of this organization.");
        }

#if (UseBilling)
        // The plan may have shrunk since the invitation was sent. Held until the membership is saved,
        // so two people accepting at once cannot both take the last seat.
        await using var seats = await entitlements.HoldAsync(Meters.Members, cancellationToken, invitation.OrganizationId);
        if (seats.Limit is { } limit && await db.Memberships.LongCountAsync(membership => membership.OrganizationId == invitation.OrganizationId, cancellationToken) >= limit)
        {
            return PlanProblems.LimitReached(Meters.Members, limit);
        }

#endif
        invitation.AcceptedAt = now;
        invitation.AcceptedBy = userId;
        db.Memberships.Add(new Membership { OrganizationId = invitation.OrganizationId, UserId = userId, Role = invitation.Role, JoinedAt = now });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            // The same user accepted twice at once: the first one counts.
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Already a member", detail: "You are already a member of this organization.");
        }

        var organization = await db.Organizations.AsNoTracking().SingleAsync(organization => organization.Id == invitation.OrganizationId, cancellationToken);
        return TypedResults.Ok(Response(organization, invitation.Role, userId));
    }

    /// <summary>
    /// Joins every organization with a pending invitation to the caller's verified email, with no
    /// token: a frontend calls it after sign-in, so people an organization added by email are in it
    /// on their first visit. An invitation past the plan's seats stays pending.
    /// </summary>
    private static async Task<Results<Ok<OrganizationResponse[]>, ProblemHttpResult>> ClaimAsync(
        ClaimsPrincipal user,
        AppDbContext db,
        TimeProvider time,
#if (UseBilling)
        Entitlements entitlements,
#endif
        CancellationToken cancellationToken)
    {
        if (await VerifiedEmailAsync(user, db, cancellationToken) is not { } email)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Email not verified",
                detail: "Invitations go to an email address. Verify yours first.");
        }

        var userId = user.GetUserId();
        var now = time.GetUtcNow();
        var normalized = email.ToUpperInvariant();
        var invitations = await db.Invitations
            .Where(invitation => invitation.NormalizedEmail == normalized && invitation.AcceptedAt == null && invitation.ExpiresAt > now)
            .OrderBy(invitation => invitation.CreatedAt)
            .ToListAsync(cancellationToken);
        var joined = new List<(Guid OrganizationId, string Role)>();
#if (UseBilling)
        // Each organization's seats are held until the save.
        await using var seats = await entitlements.HoldEachAsync(Meters.Members, invitations.Select(invitation => invitation.OrganizationId), cancellationToken);
#endif
        foreach (var invitation in invitations)
        {
            if (joined.Any(row => row.OrganizationId == invitation.OrganizationId)
                || await db.Memberships.AnyAsync(membership => membership.OrganizationId == invitation.OrganizationId && membership.UserId == userId, cancellationToken))
            {
                continue;
            }
#if (UseBilling)

            if (seats.For(invitation.OrganizationId).Limit is { } limit && await db.Memberships.LongCountAsync(membership => membership.OrganizationId == invitation.OrganizationId, cancellationToken) >= limit)
            {
                continue;
            }
#endif

            invitation.AcceptedAt = now;
            invitation.AcceptedBy = userId;
            db.Memberships.Add(new Membership { OrganizationId = invitation.OrganizationId, UserId = userId, Role = invitation.Role, JoinedAt = now });
            joined.Add((invitation.OrganizationId, invitation.Role));
        }

        if (joined.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                // Another request claimed the same invitations at the same time; it did the work.
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Already a member", detail: "You are already a member of this organization.");
            }
        }

        var ids = joined.Select(row => row.OrganizationId).ToList();
        var organizations = await db.Organizations.AsNoTracking().Where(organization => ids.Contains(organization.Id)).ToListAsync(cancellationToken);
        return TypedResults.Ok(organizations
            .OrderBy(organization => organization.Name, StringComparer.Ordinal)
            .Select(organization => Response(organization, joined.First(row => row.OrganizationId == organization.Id).Role, userId))
            .ToArray());
    }

    /// <summary>
#if (UseIdentity)
    /// The caller's email, if their account confirmed it.
#else
    /// The caller's email, if the provider says it checked it (<c>email_verified</c>).
#endif
    /// An invitation goes to an email, so only a verified one may take it.
    /// </summary>
#if (UseIdentity)
    private static async Task<string?> VerifiedEmailAsync(ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var account = await db.Users.AsNoTracking()
            .Where(account => account.Id == userId)
            .Select(account => new { account.Email, account.EmailConfirmed })
            .FirstOrDefaultAsync(cancellationToken);
        return account is { EmailConfirmed: true } ? account.Email : null;
    }
#else
    private static Task<string?> VerifiedEmailAsync(ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken)
    {
        _ = (db, cancellationToken); // The same signature as with Identity, which reads the account.
        var email = user.FindFirstValue(ClaimTypes.Email) ?? user.FindFirstValue("email");
        var verified = user.FindFirstValue("email_verified");
        return Task.FromResult(email is not null && string.Equals(verified, "true", StringComparison.OrdinalIgnoreCase) ? email : null);
    }
#endif

    private static async Task<Ok<PagedResult<OrganizationSummary>>> ListAllAsync(
        AppDbContext db,
        CancellationToken cancellationToken,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
        var organizations = db.Organizations.AsNoTracking();
        var total = await organizations.LongCountAsync(cancellationToken);
        var items = await organizations
            .OrderByDescending(organization => organization.CreatedAt).ThenByDescending(organization => organization.Id)
            .Skip(Paging.Skip(page, pageSize))
            .Take(pageSize)
            .Select(organization => new OrganizationSummary(
                organization.Id,
                organization.Name,
                organization.PersonalOwnerId != null,
                db.Memberships.Count(membership => membership.OrganizationId == organization.Id),
                organization.CreatedAt,
                organization.SuspendedAt != null,
                organization.DeletionScheduledFor))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new PagedResult<OrganizationSummary>(items, page, pageSize, total));
    }

#if (UseTenantDatabases)
    private static async Task<Ok<IReadOnlyList<TenantDatabaseStatus>>> ListDatabasesAsync(TenantDatabases databases, CancellationToken cancellationToken) =>
        TypedResults.Ok(await databases.StatusAsync(cancellationToken));

    /// <summary>
    /// For deployments that keep <c>Database:MigrateOnStartup</c> off: run the migration bundle on the
    /// main database, then call this. One database after another, so it can take a while.
    /// </summary>
    private static async Task<Ok<IReadOnlyList<TenantDatabaseStatus>>> MigrateDatabasesAsync(TenantDatabases databases, CancellationToken cancellationToken) =>
        TypedResults.Ok(await databases.MigrateAllAsync(cancellationToken));

#endif
    internal static async Task<bool> IsLastOwnerAsync(AppDbContext db, Guid organizationId, CancellationToken cancellationToken) =>
        await db.Memberships.CountAsync(membership => membership.OrganizationId == organizationId && membership.Role == OrganizationRoles.Owner, cancellationToken) <= 1;

    internal static OrganizationResponse Response(Organization organization, string role, string userId) => new(
        organization.Id,
        organization.Name,
        role,
        string.Equals(organization.PersonalOwnerId, userId, StringComparison.Ordinal),
        organization.CreatedAt,
        organization.SuspendedAt is not null,
        organization.DeletionScheduledFor);

#if (UseImpersonation)
    private static OrganizationSettingsResponse SettingsResponse(TenantSettings settings) =>
        new(settings.Language, settings.TimeZone, settings.AllowSupportAccess);
#else
    private static OrganizationSettingsResponse SettingsResponse(TenantSettings settings) =>
        new(settings.Language, settings.TimeZone);
#endif

    private static InvitationResponse InvitationResponseFrom(Invitation invitation) =>
        new(invitation.Id, invitation.Email, invitation.Role, invitation.CreatedAt, invitation.ExpiresAt);

    internal static ProblemHttpResult OwnersAndAdminsOnly() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Owners and admins only", detail: "Only the organization's owners and admins may do this.");

    internal static ProblemHttpResult OwnersOnly() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Owners only", detail: "Only the organization's owners may give or take away the owner role.");

    private static ProblemHttpResult LastOwner() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Last owner", detail: "An organization needs at least one owner. Make someone else an owner first.");
}
