using Microsoft.Extensions.DependencyInjection.Extensions;

// Runs the jobs the API queues, in its own process: the API keeps Jobs:RunServer off and this
// process runs the Hangfire server. It serves only the health endpoints.
var builder = WebApplication.CreateBuilder(args);

builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
// Lets a running job finish before the container is stopped (compose waits 35 seconds).
builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(30));

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();
// Jobs run outside a request, so changes they save have no actor.
builder.Services.AddHttpContextAccessor();
builder.Services.TryAddSingleton<ICurrentActor, HttpCurrentActor>();
// Jobs that change notes publish the change; here only search listens (see Common/AppEvents.cs).
builder.Services.AddScoped<AppEvents>();
builder.Services.AddNotes();
// Conversions run here, so this image has ffmpeg (see the Dockerfile's worker stage).
builder.AddStorage();
builder.AddMediaProcessing();
// media.ready and media.failed reach webhook subscribers through the API's delivery table.
builder.Services.AddWebhookEvents();

var app = builder.Build();

app.MapHealthEndpoints();

await app.RunAsync();
