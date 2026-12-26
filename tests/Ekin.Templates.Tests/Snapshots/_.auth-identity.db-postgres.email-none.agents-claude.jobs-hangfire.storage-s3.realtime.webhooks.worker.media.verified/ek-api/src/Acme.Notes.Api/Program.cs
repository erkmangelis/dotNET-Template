var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddJobs();
builder.AddStorage();
builder.AddIdentityAuth();
builder.Services.AddApiKeys();
builder.Services.AddScoped<AppEvents>();
builder.AddRealtime();
builder.AddWebhooks();
builder.Services.AddNotes();
builder.Services.AddNoteApi();
builder.Services.AddFiles();
builder.AddMedia();

var app = builder.Build();

app.UseApiDefaults();
app.UseRealtime();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapFileEndpoints();
v1.MapMediaEndpoints();
v1.MapRealtimeEndpoints();
v1.MapWebhookEndpoints();
v1.MapAuthEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapNoteAdminEndpoints();
admin.MapAuditAdminEndpoints();
admin.MapJobAdminEndpoints();
admin.MapUserAdminEndpoints();

app.MapRealtimeHub();

app.MapMediaPlaylists();

app.MapJobsDashboard();

await app.PrepareDatabaseAsync();
await app.PrepareStorageAsync();
await app.RunAsync();
