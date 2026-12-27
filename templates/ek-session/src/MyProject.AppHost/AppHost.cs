// Local development with .NET Aspire: `dotnet run --project src/MyProject.AppHost` starts everything
// below and opens the Aspire dashboard with the server's logs, traces and metrics.
var builder = DistributedApplication.CreateBuilder(args);

#if (UsePostgres)
// Named after the connection string the server reads (ConnectionStrings:Database). The server
// applies its migrations when it starts.
var database = builder.AddPostgres("postgres")
    .WithDataVolume()
    .AddDatabase("Database", databaseName: "app");

#endif
#if (UseRedisPresence)
// Valkey, as in compose; named after the connection string the server reads (ConnectionStrings:Presence).
var presence = builder.AddValkey("Presence");

#endif
// The test page is at the server's address; the dashboard links to it.
builder.AddDotnetProject("server", "../MyProject.Server/MyProject.Server.csproj")
#if (UsePostgres)
    .WithReference(database)
    .WaitFor(database)
#endif
#if (UseRedisPresence)
    .WithReference(presence)
    .WaitFor(presence)
#endif
    .WithHttpHealthCheck("/health/ready");

await builder.Build().RunAsync();
