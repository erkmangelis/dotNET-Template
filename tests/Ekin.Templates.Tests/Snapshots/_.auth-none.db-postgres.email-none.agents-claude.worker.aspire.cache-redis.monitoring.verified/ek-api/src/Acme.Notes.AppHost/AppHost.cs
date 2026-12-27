// Local development with .NET Aspire: `dotnet run --project src/Acme.Notes.AppHost` starts everything
// below and opens the Aspire dashboard with their logs, traces and metrics. See docs/aspire.md.
var builder = DistributedApplication.CreateBuilder(args);

// The resource is named after the connection string the apps read (ConnectionStrings:Default).
var database = builder.AddPostgres("postgres")
    .WithDataVolume()
    .AddDatabase("Default", databaseName: "app");

// Valkey, as in compose; named after the connection string the apps read (ConnectionStrings:Cache).
var cache = builder.AddValkey("Cache");

// In Development the API applies migrations when it starts.
var api = builder.AddDotnetProject("api", "../Acme.Notes.Api/Acme.Notes.Api.csproj")
    .WithReference(database)
    .WaitFor(database)
    .WithReference(cache)
    .WaitFor(cache)
    .WithHttpHealthCheck("/health/ready");

builder.AddDotnetProject("worker", "../Acme.Notes.Worker/Acme.Notes.Worker.csproj")
    .WithReference(database)
    .WithReference(cache)
    .WaitFor(api);

await builder.Build().RunAsync();
