var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
builder.Services.AddNotes();
builder.Services.AddNoteApi();
builder.AddGrpcApi();
builder.AddGraphQLApi();

var app = builder.Build();

app.UseApiDefaults();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

app.MapGrpcApi();

app.MapGraphQLApi();

await app.PrepareDatabaseAsync();
await app.RunAsync();
