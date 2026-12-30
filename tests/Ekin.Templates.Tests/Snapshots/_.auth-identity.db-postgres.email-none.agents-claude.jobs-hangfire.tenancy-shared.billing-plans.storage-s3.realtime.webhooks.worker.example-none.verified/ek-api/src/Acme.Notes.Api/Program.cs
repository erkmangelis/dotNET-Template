var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
builder.AddStorage();
builder.AddIdentityAuth();
builder.Services.AddApiKeys();
builder.Services.AddTenancy();
builder.Services.AddCompliance();
builder.AddBilling();
builder.Services.AddScoped<AppEvents>();
builder.AddRealtime();
builder.AddWebhooks();
builder.Services.AddFiles();

var app = builder.Build();

// Before anything that opens a connection: on an empty SQL Server the migration creates the
// database, and a connection tried before that (Hangfire's storage, mapped below) fails the start.
await app.PrepareDatabaseAsync();

app.UseApiDefaults();
app.UseRealtime();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
var v1 = api.MapVersionedGroup(ApiVersions.V1);
// Your features go here, each in its own folder under Features/ (see .ai/workflows/add-feature.md):
// v1.MapOrderEndpoints();
v1.MapFileEndpoints();
v1.MapRealtimeEndpoints();
v1.MapWebhookEndpoints();
v1.MapAuthEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();
v1.MapOrganizationEndpoints();
v1.MapComplianceEndpoints();
v1.MapBillingEndpoints();

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapAuditAdminEndpoints();
admin.MapOrganizationAdminEndpoints();
admin.MapApprovalAdminEndpoints();
admin.MapBillingAdminEndpoints();
admin.MapImpersonationAdminEndpoints();
admin.MapJobAdminEndpoints();
admin.MapUserAdminEndpoints();

app.MapRealtimeHub();

app.MapJobsDashboard();

await app.PrepareStorageAsync();
await app.RunAsync();
