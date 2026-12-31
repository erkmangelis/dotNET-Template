using Microsoft.Extensions.DependencyInjection.Extensions;

// Runs the jobs the API queues, in its own process: the API keeps Jobs:RunServer off and this
// process runs the Hangfire server. It serves only the health endpoints.
var builder = WebApplication.CreateBuilder(args);

builder.AddObservability();
builder.AddDatabase();
#if (UseSmtp)
builder.AddEmail();
#endif
#if (UseCache)
builder.AddCaching();
#endif
builder.AddJobs();
#if (UseMessaging)
// Jobs send messages through the same outbox as the API, so a job's integration events and app events
// are saved with its change. The worker only sends: the API listens and runs the handlers.
builder.AddMessaging(listen: false);
#endif
// Lets a running job finish before the container is stopped (compose waits 35 seconds).
builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(30));

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();
#if (UseAuth)
// Jobs run outside a request, so changes they save have no actor.
builder.Services.AddHttpContextAccessor();
builder.Services.TryAddSingleton<ICurrentActor, HttpCurrentActor>();
#endif
#if (UseAppEvents && UseRag && UseSearch)
// Jobs that change data publish the change; here only search and retrieval listen (see Common/AppEvents.cs).
#elif (UseAppEvents && UseRag)
// Jobs that change data publish the change; here only retrieval listens (see Common/AppEvents.cs).
#elif (UseAppEvents)
// Jobs that change data publish the change; here only search listens (see Common/AppEvents.cs).
#endif
#if (UseAppEvents)
builder.Services.AddScoped<AppEvents>();
#endif
#if (UseSearch)
builder.Services.AddSearchIndexing();
#endif
#if (UseRag)
builder.Services.AddRetrievalIndexing();
#endif
#if (UseNotes)
builder.Services.AddNotes();
#endif
#if (UseMedia)
// Conversions run here, so this image has ffmpeg (see the Dockerfile's worker stage).
builder.AddStorage();
builder.AddMediaProcessing();
#endif
#if (UseMedia && UseWebhooks)
// media.ready and media.failed reach webhook subscribers through the API's delivery table.
builder.Services.AddWebhookEvents();
#endif

var app = builder.Build();

app.MapHealthEndpoints();

await app.RunAsync();
