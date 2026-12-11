var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddCaching();
builder.AddJobs();
builder.Services.AddNotes();
builder.Services.AddNoteApi();

var app = builder.Build();

app.UseApiDefaults();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

app.MapJobsDashboard();

await app.PrepareDatabaseAsync();
await app.RunAsync();
