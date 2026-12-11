var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
builder.AddIdentityAuth();
builder.Services.AddApiKeys();
builder.Services.AddNotes();
builder.Services.AddNoteApi();
builder.AddGraphQLApi();

var app = builder.Build();

app.UseApiDefaults();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapAuthEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapNoteAdminEndpoints();
admin.MapAuditAdminEndpoints();
admin.MapJobAdminEndpoints();
admin.MapUserAdminEndpoints();

app.MapGraphQLApi();

await app.PrepareDatabaseAsync();
await app.RunAsync();
