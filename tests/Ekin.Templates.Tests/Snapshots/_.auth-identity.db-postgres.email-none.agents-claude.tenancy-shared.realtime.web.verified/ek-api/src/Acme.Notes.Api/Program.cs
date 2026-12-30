var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddIdentityAuth();
builder.Services.AddApiKeys();
builder.Services.AddTenancy();
builder.Services.AddCompliance();
builder.Services.AddScoped<AppEvents>();
builder.AddRealtime();
builder.Services.AddNotes();
builder.Services.AddNoteApi();

var app = builder.Build();

// Before anything that opens a connection: on an empty SQL Server the migration creates the
// database, and a connection tried before that (a job store's, for one) fails the start.
await app.PrepareDatabaseAsync();

app.UseApiDefaults();
app.UseRealtime();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapRealtimeEndpoints();
v1.MapAuthEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();
v1.MapOrganizationEndpoints();
v1.MapComplianceEndpoints();

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapNoteAdminEndpoints();
admin.MapAuditAdminEndpoints();
admin.MapOrganizationAdminEndpoints();
admin.MapApprovalAdminEndpoints();
admin.MapImpersonationAdminEndpoints();
admin.MapUserAdminEndpoints();

app.MapRealtimeHub();

// Last: index.html for every other path that is not the API's (docs/web.md).
app.MapWebAppFallback();

await app.RunAsync();
