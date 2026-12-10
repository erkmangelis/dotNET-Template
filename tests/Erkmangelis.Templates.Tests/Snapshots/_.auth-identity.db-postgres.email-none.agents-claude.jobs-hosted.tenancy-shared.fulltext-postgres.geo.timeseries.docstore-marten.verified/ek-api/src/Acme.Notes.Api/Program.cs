var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
builder.AddIdentityAuth();
builder.Services.AddApiKeys();
builder.Services.AddTenancy();
builder.Services.AddCompliance();
builder.Services.AddScoped<AppEvents>();
builder.Services.AddNotes();
builder.Services.AddNoteApi();
builder.AddSearch();
builder.AddPlaces();
builder.AddReadings();
builder.AddChecklists();

var app = builder.Build();

app.UseApiDefaults();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapPlaceEndpoints();
v1.MapReadingEndpoints();
v1.MapChecklistEndpoints();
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
admin.MapJobAdminEndpoints();
admin.MapUserAdminEndpoints();
admin.MapSearchAdminEndpoints();

await app.PrepareDatabaseAsync();
await app.RunAsync();
