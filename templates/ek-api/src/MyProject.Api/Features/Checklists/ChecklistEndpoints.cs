using System.ComponentModel.DataAnnotations;
#if (UseAuth)
using System.Security.Claims;
#endif
using JasperFx;
using Marten;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Checklists;

public sealed record ChecklistItemRequest
{
    [Required]
    [StringLength(Checklist.ItemTextMaxLength, MinimumLength = 1)]
    public string Text { get; init; } = "";

    public bool Done { get; init; }
}

public sealed record CreateChecklistRequest
{
    [Required]
    [StringLength(Checklist.TitleMaxLength, MinimumLength = 1)]
    public string Title { get; init; } = "";

    [MaxLength(Checklist.MaxItems)]
    public IReadOnlyList<ChecklistItemRequest> Items { get; init; } = [];

    [MaxLength(Checklist.MaxTags)]
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>The whole checklist, as it should be after the change, with the version it was read at.</summary>
public sealed record UpdateChecklistRequest
{
    [Required]
    [StringLength(Checklist.TitleMaxLength, MinimumLength = 1)]
    public string Title { get; init; } = "";

    [MaxLength(Checklist.MaxItems)]
    public IReadOnlyList<ChecklistItemRequest> Items { get; init; } = [];

    [MaxLength(Checklist.MaxTags)]
    public IReadOnlyList<string> Tags { get; init; } = [];

    [Required]
    public Guid? Version { get; init; }
}

public sealed record ChecklistQuery
{
    /// <summary>Only checklists with this tag.</summary>
    [StringLength(Checklist.TagMaxLength)]
    public string? Tag { get; init; }

    /// <summary>Only checklists with at least one item still open.</summary>
    public bool? Open { get; init; }
}

public sealed record ChecklistItemResponse(string Text, bool Done);

public sealed record ChecklistResponse(
    Guid Id,
    string Title,
    IReadOnlyList<ChecklistItemResponse> Items,
    IReadOnlyList<string> Tags,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    Guid Version)
{
    internal static ChecklistResponse From(Checklist checklist) => new(
        checklist.Id,
        checklist.Title,
        [.. checklist.Items.Select(item => new ChecklistItemResponse(item.Text, item.Done))],
        checklist.Tags,
        checklist.CreatedAt,
        checklist.UpdatedAt,
        checklist.Version);
}

internal static class ChecklistEndpoints
{
    /// <summary>The PostgreSQL schema Marten's tables live in, apart from the EF Core tables.</summary>
    public const string Schema = "documents";

    public const int MaxChecklists = 500;

    public static WebApplicationBuilder AddChecklists(this WebApplicationBuilder builder)
    {
        var marten = builder.Services.AddMarten(services =>
        {
            var options = new StoreOptions();
            options.Connection(services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString!);
            options.DatabaseSchemaName = Schema;
            options.UseSystemTextJsonForSerialization();
            // Marten creates and extends its own tables, functions and indexes; it never drops a column
            // or a table. That happens once, at startup (below), not on the first request.
            options.AutoCreateSchemaObjects = AutoCreate.CreateOrUpdate;
            options.Schema.For<Checklist>()
                .UseOptimisticConcurrency(true)
                // A GIN index on the whole document serves "tags contain x" and other containment queries.
                .GinIndexJsonData()
#if (UseAuth)
                // Copied out of the JSON into a column of its own, so "my checklists" is a plain index lookup.
                .Duplicate(checklist => checklist.OwnerId)
#endif
#if (UseTenancy)
                // Conjoined tenancy: one table for every organization, with a tenant_id column Marten adds
                // to every query of a session opened for an organization.
                .MultiTenanted()
#endif
                ;
            return options;
        });
#if (UseTenancy)
        // Every session the endpoints get is opened for the caller's organization.
        marten.BuildSessionsWith<OrganizationSessions>(ServiceLifetime.Scoped);
        builder.Services.AddScoped<IOrganizationData, ChecklistData>();
#else
        marten.UseLightweightSessions();
#endif
        // Unlike the EF Core tables, which the migration bundle creates, Marten brings its schema up to
        // date whenever the app starts, in every environment: the database user needs to be allowed to
        // create tables in the documents schema. See docs/document-store.md for the alternative.
        marten.ApplyAllDatabaseChangesOnStartup();
        return builder;
    }

    public static IEndpointRouteBuilder MapChecklistEndpoints(this IEndpointRouteBuilder routes)
    {
#if (UseTenancy)
        var checklists = routes.MapGroup("/checklists").WithTags("Checklists").RequireOrganization().RequireAuthorization();
#elif (UseAuth)
        var checklists = routes.MapGroup("/checklists").WithTags("Checklists").RequireAuthorization();
#else
        var checklists = routes.MapGroup("/checklists").WithTags("Checklists");
#endif
        checklists.MapPost("/", CreateAsync).WithName("CreateChecklist").WithSummary("Create a checklist");
        checklists.MapGet("/", ListAsync).WithName("ListChecklists").WithSummary("List checklists, newest first, by tag or with open items");
        checklists.MapGet("/{id:guid}", GetAsync).WithName("GetChecklist").WithSummary("Get a checklist");
        checklists.MapPut("/{id:guid}", UpdateAsync).WithName("UpdateChecklist").WithSummary("Replace a checklist; send the version you read");
        checklists.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteChecklist").WithSummary("Delete a checklist");
        return routes;
    }

#if (UseAuth)
    private static async Task<Created<ChecklistResponse>> CreateAsync(CreateChecklistRequest request, IDocumentSession session, ClaimsPrincipal user, TimeProvider time, CancellationToken cancellationToken)
#else
    private static async Task<Created<ChecklistResponse>> CreateAsync(CreateChecklistRequest request, IDocumentSession session, TimeProvider time, CancellationToken cancellationToken)
#endif
    {
        var now = time.GetUtcNow();
        var checklist = new Checklist
        {
            Id = Guid.CreateVersion7(now),
            Title = request.Title.Trim(),
            Items = Items(request.Items),
            Tags = Tags(request.Tags),
#if (UseAuth)
            OwnerId = user.GetUserId(),
#endif
            CreatedAt = now,
            UpdatedAt = now,
        };
        session.Insert(checklist);
        await session.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/checklists/{checklist.Id}", ChecklistResponse.From(checklist));
    }

#if (UseAuth)
    private static async Task<Ok<List<ChecklistResponse>>> ListAsync([AsParameters] ChecklistQuery query, IQuerySession session, ClaimsPrincipal user, CancellationToken cancellationToken)
#else
    private static async Task<Ok<List<ChecklistResponse>>> ListAsync([AsParameters] ChecklistQuery query, IQuerySession session, CancellationToken cancellationToken)
#endif
    {
#if (UseAuth)
        var ownerId = user.GetUserId();
        var checklists = session.Query<Checklist>().Where(checklist => checklist.OwnerId == ownerId);
#else
        IQueryable<Checklist> checklists = session.Query<Checklist>();
#endif
        if (query.Tag is { Length: > 0 } tag)
        {
            var wanted = tag.Trim().ToLowerInvariant();
            checklists = checklists.Where(checklist => checklist.Tags.Contains(wanted));
        }

        if (query.Open == true)
        {
            // Marten turns this into a query inside the JSON array of items.
            checklists = checklists.Where(checklist => checklist.Items.Any(item => !item.Done));
        }

        var found = await checklists.OrderByDescending(checklist => checklist.CreatedAt).Take(MaxChecklists).ToListAsync(cancellationToken);
        return TypedResults.Ok(found.Select(ChecklistResponse.From).ToList());
    }

#if (UseAuth)
    private static async Task<Results<Ok<ChecklistResponse>, NotFound>> GetAsync(Guid id, IQuerySession session, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        await session.LoadAsync<Checklist>(id, cancellationToken) is { } checklist && checklist.OwnerId == user.GetUserId()
            ? TypedResults.Ok(ChecklistResponse.From(checklist))
            : TypedResults.NotFound();
#else
    private static async Task<Results<Ok<ChecklistResponse>, NotFound>> GetAsync(Guid id, IQuerySession session, CancellationToken cancellationToken) =>
        await session.LoadAsync<Checklist>(id, cancellationToken) is { } checklist
            ? TypedResults.Ok(ChecklistResponse.From(checklist))
            : TypedResults.NotFound();
#endif

    /// <summary>
    /// Replaces the document. The version check runs twice: here, for a clear answer, and in the
    /// database when Marten saves, which also catches a change that lands between the two.
    /// </summary>
#if (UseAuth)
    private static async Task<Results<Ok<ChecklistResponse>, NotFound, ProblemHttpResult>> UpdateAsync(Guid id, UpdateChecklistRequest request, IDocumentSession session, ClaimsPrincipal user, TimeProvider time, CancellationToken cancellationToken)
#else
    private static async Task<Results<Ok<ChecklistResponse>, NotFound, ProblemHttpResult>> UpdateAsync(Guid id, UpdateChecklistRequest request, IDocumentSession session, TimeProvider time, CancellationToken cancellationToken)
#endif
    {
#if (UseAuth)
        if (await session.LoadAsync<Checklist>(id, cancellationToken) is not { } checklist || checklist.OwnerId != user.GetUserId())
#else
        if (await session.LoadAsync<Checklist>(id, cancellationToken) is not { } checklist)
#endif
        {
            return TypedResults.NotFound();
        }

        if (checklist.Version != request.Version)
        {
            return Conflict();
        }

        checklist.Title = request.Title.Trim();
        checklist.Items = Items(request.Items);
        checklist.Tags = Tags(request.Tags);
        checklist.UpdatedAt = time.GetUtcNow();
        session.UpdateExpectedVersion(checklist, request.Version!.Value);
        try
        {
            await session.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyException)
        {
            return Conflict();
        }

        return TypedResults.Ok(ChecklistResponse.From(checklist));
    }

#if (UseAuth)
    private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, IDocumentSession session, ClaimsPrincipal user, CancellationToken cancellationToken)
#else
    private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, IDocumentSession session, CancellationToken cancellationToken)
#endif
    {
#if (UseAuth)
        if (await session.LoadAsync<Checklist>(id, cancellationToken) is not { } checklist || checklist.OwnerId != user.GetUserId())
#else
        if (await session.LoadAsync<Checklist>(id, cancellationToken) is not { } checklist)
#endif
        {
            return TypedResults.NotFound();
        }

        session.Delete(checklist);
        await session.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static ProblemHttpResult Conflict() =>
        TypedResults.Problem(
            "The checklist changed since you read it. Read it again, then send your change with the new version.",
            statusCode: StatusCodes.Status409Conflict,
            title: "Version conflict");

    private static List<ChecklistItem> Items(IReadOnlyList<ChecklistItemRequest> items) =>
        [.. items.Select(item => new ChecklistItem { Text = item.Text.Trim(), Done = item.Done })];

    /// <summary>Tags are compared as lower case, kept once each, and blank ones dropped.</summary>
    private static List<string> Tags(IReadOnlyList<string> tags) =>
        [.. tags.Select(tag => tag.Trim().ToLowerInvariant()).Where(tag => tag.Length is > 0 and <= Checklist.TagMaxLength).Distinct()];
}
#if (UseTenancy)

/// <summary>
/// Opens Marten sessions for the caller's organization, so every query and save is scoped to it.
/// Without an organization it refuses, like the tenant filter of the relational tables.
/// </summary>
internal sealed class OrganizationSessions(IDocumentStore store, ITenantContext tenant) : ISessionFactory
{
    public IQuerySession QuerySession() => store.QuerySession(TenantId);

    public IDocumentSession OpenSession() => store.LightweightSession(TenantId);

    private string TenantId => ChecklistData.TenantId(
        tenant.OrganizationId ?? throw new InvalidOperationException("Checklists are read and written only inside an organization."));
}

/// <summary>Checklists live in Marten's tables, so an organization's export and deletion reach them here.</summary>
internal sealed class ChecklistData(IDocumentStore store) : IOrganizationData
{
    /// <summary>The Marten tenant id of an organization.</summary>
    public static string TenantId(Guid organizationId) => organizationId.ToString("N");

    public async Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken)
    {
        await using var session = store.QuerySession(TenantId(organizationId));
        var checklists = await session.Query<Checklist>().OrderBy(checklist => checklist.CreatedAt).ToListAsync(cancellationToken);
        await archive.WriteJsonAsync("checklists.json", checklists.Select(ChecklistResponse.From).ToList(), cancellationToken);
    }

    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var session = store.LightweightSession(TenantId(organizationId));
        session.DeleteWhere<Checklist>(checklist => true);
        await session.SaveChangesAsync(cancellationToken);
    }
}
#endif
