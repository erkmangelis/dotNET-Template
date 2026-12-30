var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();

var app = builder.Build();

app.UseApiDefaults();
app.MapHealthEndpoints();

// Your features go here, each in its own folder under Features/ (see .ai/workflows/add-feature.md):
// var v1 = app.NewVersionedApi().MapVersionedGroup(ApiVersions.V1);
// v1.MapOrderEndpoints();

await app.RunAsync();
