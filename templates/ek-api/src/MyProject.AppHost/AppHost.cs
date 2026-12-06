// Local development with .NET Aspire: `dotnet run --project src/MyProject.AppHost` starts everything
// below and opens the Aspire dashboard with their logs, traces and metrics. See docs/aspire.md.
var builder = DistributedApplication.CreateBuilder(args);

#if (UsePostgres)
// The resource is named after the connection string the apps read (ConnectionStrings:Default).
#if (UseGeo && UseTimeseries)
// TimescaleDB's image with PostGIS, as in compose. It keeps its data under /home/postgres/pgdata.
var database = builder.AddPostgres("postgres")
    .WithImage("timescale/timescaledb-ha", "pg18-ts2.26")
    .WithVolume("ek-app-slug-postgres", "/home/postgres/pgdata")
    .AddDatabase("Default", databaseName: "app");
#elif (UseTimeseries)
// PostgreSQL with TimescaleDB (Apache-2 edition), as in compose.
var database = builder.AddPostgres("postgres")
    .WithImage("timescale/timescaledb", "2.26.0-pg18-oss")
    .WithDataVolume()
    .AddDatabase("Default", databaseName: "app");
#elif (UseGeo)
// PostgreSQL with PostGIS, as in compose.
var database = builder.AddPostgres("postgres")
    .WithImage("postgis/postgis", "18-3.7-alpine")
    .WithDataVolume()
    .AddDatabase("Default", databaseName: "app");
#else
var database = builder.AddPostgres("postgres")
    .WithDataVolume()
    .AddDatabase("Default", databaseName: "app");
#endif

#elif (UseSqlServer)
// The resource is named after the connection string the apps read (ConnectionStrings:Default).
var database = builder.AddSqlServer("sqlserver")
    .WithDataVolume()
    .AddDatabase("Default", databaseName: "app");

#endif
#if (UseRedis)
// Valkey, as in compose; named after the connection string the apps read (ConnectionStrings:Cache).
var cache = builder.AddValkey("Cache");

#endif
#if (UseMessaging)
// RabbitMQ with its management UI, as in compose; named after the connection string the API reads
// (ConnectionStrings:Messaging).
var broker = builder.AddRabbitMQ("Messaging")
    .WithManagementPlugin();

#endif
#if (UseMeilisearch)
// Meilisearch, as in compose. Aspire makes up the master key and hands it to the API.
var searchKey = ParameterResourceBuilderExtensions.CreateDefaultPasswordParameter(builder, "search-key", special: false);
var search = builder.AddContainer("search", "getmeili/meilisearch", "v1.59")
    .WithEnvironment("MEILI_MASTER_KEY", searchKey)
    .WithEnvironment("MEILI_NO_ANALYTICS", "true")
    .WithHttpEndpoint(targetPort: 7700, name: "http")
    .WithVolume("ek-app-slug-search", "/meili_data")
    .WithHttpHealthCheck("/health");

#endif
#if (UseDatabase)
// In Development the API applies migrations when it starts.
#endif
#if (UseWorker)
var api = builder.AddProject<Projects.MyProject_Api>("api")
#else
builder.AddProject<Projects.MyProject_Api>("api")
#endif
#if (UsePostgres || UseSqlServer)
    .WithReference(database)
    .WaitFor(database)
#endif
#if (UseRedis)
    .WithReference(cache)
    .WaitFor(cache)
#endif
#if (UseMessaging)
    .WithReference(broker)
    .WaitFor(broker)
#endif
#if (UseMeilisearch)
    .WithEnvironment("OutboundHttp__Meilisearch__BaseAddress", search.GetEndpoint("http"))
    .WithEnvironment("Search__Meilisearch__ApiKey", searchKey)
    .WaitFor(search)
#endif
    .WithHttpHealthCheck("/health/ready");
#if (UseWorker)

builder.AddProject<Projects.MyProject_Worker>("worker")
#if (UsePostgres || UseSqlServer)
    .WithReference(database)
#endif
#if (UseRedis)
    .WithReference(cache)
#endif
    .WaitFor(api);
#endif

await builder.Build().RunAsync();
