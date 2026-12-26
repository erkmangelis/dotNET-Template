var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
builder.AddStorage();
builder.Services.AddNotes();
builder.Services.AddNoteApi();
builder.Services.AddFiles();
builder.AddMedia();

var app = builder.Build();

app.UseApiDefaults();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapFileEndpoints();
v1.MapMediaEndpoints();

app.MapMediaPlaylists();

app.MapJobsDashboard();

await app.PrepareDatabaseAsync();
await app.PrepareStorageAsync();
await app.RunAsync();
