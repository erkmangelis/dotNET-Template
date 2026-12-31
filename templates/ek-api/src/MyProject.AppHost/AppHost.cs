// Local development with .NET Aspire: `dotnet run --project src/MyProject.AppHost` starts everything
// below and opens the Aspire dashboard with their logs, traces and metrics. See docs/aspire.md.
var builder = DistributedApplication.CreateBuilder(args);

#if (UsePostgres)
// The resource is named after the connection string the apps read (ConnectionStrings:Default).
#if ((UseGeo && UseTimeseries) || (UseRag && UseGeo) || (UseRag && UseTimeseries))
#if (UseGeo && UseTimeseries && UseRag)
// TimescaleDB's image with PostGIS and pgvector, as in compose. It keeps its data under /home/postgres/pgdata.
#elif (UseGeo && UseTimeseries)
// TimescaleDB's image with PostGIS, as in compose. It keeps its data under /home/postgres/pgdata.
#elif (UseTimeseries)
// TimescaleDB's image with pgvector, as in compose. It keeps its data under /home/postgres/pgdata.
#else
// The image with PostGIS and pgvector, as in compose. It keeps its data under /home/postgres/pgdata.
#endif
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
#elif (UseRag)
// PostgreSQL with pgvector, as in compose.
var database = builder.AddPostgres("postgres")
    .WithImage("pgvector/pgvector", "1.0.0-pg18")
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
#if (UseOllama)
// Ollama, as in compose. Pull the models once, from the container's Exec in the dashboard or with
// docker exec: ollama pull phi4-mini (and nomic-embed-text with retrieval).
var ollama = builder.AddContainer("ollama", "ollama/ollama", "0.40.21")
    .WithHttpEndpoint(targetPort: 11434, name: "http")
    .WithVolume("ek-app-slug-ollama", "/root/.ollama");

#elif (UseOpenAi)
// The AI provider's key: the dashboard asks for it, or set Parameters:ai-key in the AppHost's user secrets.
var aiKey = builder.AddParameter("ai-key", secret: true);

#endif
#if (UseDatabase)
// In Development the API applies migrations when it starts.
#endif
#if (UseWorker)
var api = builder.AddDotnetProject("api", "../MyProject.Api/MyProject.Api.csproj")
#else
builder.AddDotnetProject("api", "../MyProject.Api/MyProject.Api.csproj")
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
    .WithEnvironment("Search__Meilisearch__Key", searchKey)
    .WaitFor(search)
#endif
#if (UseOllama)
    .WithEnvironment("Ai__Endpoint", ReferenceExpression.Create($"{ollama.GetEndpoint("http")}/v1"))
#elif (UseOpenAi)
    .WithEnvironment("Ai__Key", aiKey)
#endif
    .WithHttpHealthCheck("/health/ready");
#if (UseWorker)

builder.AddDotnetProject("worker", "../MyProject.Worker/MyProject.Worker.csproj")
#if (UsePostgres || UseSqlServer)
    .WithReference(database)
#endif
#if (UseRedis)
    .WithReference(cache)
#endif
#if (UseMessaging)
    .WithReference(broker)
#endif
    .WaitFor(api);
#endif

await builder.Build().RunAsync();
