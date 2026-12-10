using HotChocolate.AspNetCore;
using HotChocolate.Execution;
using HotChocolate.Types;

namespace MyProject.Api.Features.GraphQL;

/// <summary>GraphQL settings, bound from the <c>GraphQL</c> section.</summary>
internal sealed class GraphQLSettings
{
    public const string SectionName = "GraphQL";

    /// <summary>How deep a query may nest. Notes are flat, so a deep query is an attack.</summary>
    public int MaxDepth { get; init; } = 8;
}

internal static class GraphQLSetup
{
    public static WebApplicationBuilder AddGraphQLApi(this WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection(GraphQLSettings.SectionName).Get<GraphQLSettings>() ?? new GraphQLSettings();
        var development = builder.Environment.IsDevelopment();

        builder.Services
            .AddGraphQLServer()
#if (UseAuth)
            .AddAuthorization()
#endif
            .AddQueryType<NoteQueryType>()
            .AddMutationType<NoteMutationType>()
            .AddType<NoteType>()
            .AddFiltering()
            .AddSorting()
            .AddProjections()
            .AddDataLoader<NoteByIdDataLoader>()
            // One DbContext per request, as everywhere else: it carries the request's organization.
            // A DbContext runs one query at a time, so resolvers run one after another; the
            // DataLoader still batches.
            .ModifyOptions(options =>
            {
                options.DefaultQueryDependencyInjectionScope = DependencyInjectionScope.Request;
                options.DefaultResolverStrategy = ExecutionStrategy.Serial;
            })
            .AddMaxExecutionDepthRule(settings.MaxDepth)
            // Cost analysis is on by default: a query whose estimated cost passes the limits is refused before it runs.
            .ModifyRequestOptions(options => options.IncludeExceptionDetails = development)
            .DisableIntrospection(!development);

        return builder;
    }

    public static WebApplication MapGraphQLApi(this WebApplication app)
    {
        var development = app.Environment.IsDevelopment();
        Action<GraphQLServerOptions> options = server =>
        {
            // The Nitro IDE at /graphql is for development only (see docs/graphql.md for its licence).
            server.Tool.Enable = development;
            server.EnableSchemaRequests = development;
            // No file uploads: notes have none, and multipart requests are one more way in.
            server.EnableMultipartRequests = false;
        };
#if (UseTenancy)
        // Organizations work as on /v1/notes: the X-Organization-Id header, or the caller's personal one.
        app.MapGraphQL().WithOptions(options).RequireOrganization();
#else
        app.MapGraphQL().WithOptions(options);
#endif
        return app;
    }
}
