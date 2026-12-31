using Microsoft.Extensions.DependencyInjection.Extensions;

// Runs the jobs the API queues, in its own process: the API keeps Jobs:RunServer off and this
// process runs the Hangfire server. It serves only the health endpoints.
var builder = WebApplication.CreateBuilder(args);

builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
// Jobs send messages through the same outbox as the API, so a job's integration events and app events
// are saved with its change. The worker only sends: the API listens and runs the handlers.
builder.AddMessaging(listen: false);
// Lets a running job finish before the container is stopped (compose waits 35 seconds).
builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(30));

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();
// Jobs run outside a request, so changes they save have no actor.
builder.Services.AddHttpContextAccessor();
builder.Services.TryAddSingleton<ICurrentActor, HttpCurrentActor>();
builder.Services.AddNotes();

var app = builder.Build();

app.MapHealthEndpoints();

await app.RunAsync();
