// Local development with .NET Aspire: `dotnet run --project src/Acme.Live.AppHost` starts everything
// below and opens the Aspire dashboard with the server's logs, traces and metrics.
var builder = DistributedApplication.CreateBuilder(args);

// Named after the connection string the server reads (ConnectionStrings:Database). The server
// applies its migrations when it starts.
var database = builder.AddPostgres("postgres")
    .WithDataVolume()
    .AddDatabase("Database", databaseName: "app");

// Valkey, as in compose; named after the connection string the server reads (ConnectionStrings:Presence).
var presence = builder.AddValkey("Presence");

// The test page is at the server's address; the dashboard links to it.
builder.AddDotnetProject("server", "../Acme.Live.Server/Acme.Live.Server.csproj")
    .WithReference(database)
    .WaitFor(database)
    .WithReference(presence)
    .WaitFor(presence)
    .WithHttpHealthCheck("/health/ready");

await builder.Build().RunAsync();
