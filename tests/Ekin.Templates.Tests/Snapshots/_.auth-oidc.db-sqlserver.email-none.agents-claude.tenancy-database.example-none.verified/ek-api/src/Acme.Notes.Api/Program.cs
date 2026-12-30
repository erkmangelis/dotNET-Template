var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddOidcAuth();
builder.Services.AddApiKeys();
builder.Services.AddTenancy();
builder.Services.AddCompliance();

var app = builder.Build();

// Before anything that opens a connection: on an empty SQL Server the migration creates the
// database, and a connection tried before that (Hangfire's storage, mapped below) fails the start.
await app.PrepareDatabaseAsync();

app.UseApiDefaults();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
var v1 = api.MapVersionedGroup(ApiVersions.V1);
// Your features go here, each in its own folder under Features/ (see .ai/workflows/add-feature.md):
// v1.MapOrderEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();
v1.MapOrganizationEndpoints();
v1.MapComplianceEndpoints();

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapAuditAdminEndpoints();
admin.MapOrganizationAdminEndpoints();
admin.MapApprovalAdminEndpoints();

await app.RunAsync();
