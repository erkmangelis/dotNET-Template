var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
#if (UseDatabase)
builder.AddDatabase();
#endif
#if (UseSmtp)
builder.AddEmail();
#endif
#if (UseCache)
builder.AddCaching();
#endif
#if (UseJobs)
builder.AddJobs();
#endif
#if (UseStorage)
builder.AddStorage();
#endif
#if (UseIdentity)
builder.AddIdentityAuth();
#elif (UseOidc)
builder.AddOidcAuth();
#endif
#if (UseAuth)
builder.Services.AddApiKeys();
#endif
#if (UseTenancy)
builder.Services.AddTenancy();
builder.Services.AddCompliance();
#endif
#if (UseBilling)
builder.AddBilling();
#endif
#if (UseAppEvents)
builder.Services.AddScoped<AppEvents>();
#endif
#if (UseRealtime)
builder.AddRealtime();
#endif
#if (UseWebhooks)
builder.AddWebhooks();
#endif
#if (UseNotifications)
builder.AddNotifications();
#endif
#if (UseNotes)
builder.Services.AddNotes();
builder.Services.AddNoteApi();
#endif
#if (UseSearch)
builder.AddSearch();
#endif
#if (UseGeo)
builder.AddPlaces();
#endif
#if (UseTimeseries)
builder.AddReadings();
#endif
#if (UseMarten)
builder.AddChecklists();
#endif
#if (UseAi)
builder.AddAi();
#endif
#if (UseGrpc)
builder.AddGrpcApi();
#endif
#if (UseGraphql)
builder.AddGraphQLApi();
#endif
#if (UseMessaging)
builder.AddMessaging();
#endif
#if (UseStorage)
builder.Services.AddFiles();
#endif
#if (UseMedia)
builder.AddMedia();
#endif

var app = builder.Build();
#if (UseDatabase)

// Before anything that opens a connection: on an empty SQL Server the migration creates the
// database, and a connection tried before that (a job store's, for one) fails the start.
await app.PrepareDatabaseAsync();
#endif

app.UseApiDefaults();
#if (UseRealtime)
app.UseRealtime();
#endif
app.MapHealthEndpoints();

#if (UseNotes)
var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();
#if (UseAuth || UseStorage || UseRealtime || UseWebhooks || UseGeo || UseTimeseries || UseMarten || UseAi)

var v1 = api.MapVersionedGroup(ApiVersions.V1);
#endif
#elif (UseAuth || UseStorage || UseRealtime || UseWebhooks || UseGeo || UseTimeseries || UseMarten || UseAi)
var api = app.NewVersionedApi();
var v1 = api.MapVersionedGroup(ApiVersions.V1);
// Your features go here, each in its own folder under Features/ (docs/add-a-feature.md walks through one):
// v1.MapOrderEndpoints();
#else
// Your features go here, each in its own folder under Features/ (docs/add-a-feature.md walks through one):
// var v1 = app.NewVersionedApi().MapVersionedGroup(ApiVersions.V1);
// v1.MapOrderEndpoints();
#endif
#if (UseStorage)
v1.MapFileEndpoints();
#endif
#if (UseMedia)
v1.MapMediaEndpoints();
#endif
#if (UseRealtime)
v1.MapRealtimeEndpoints();
#endif
#if (UseWebhooks)
v1.MapWebhookEndpoints();
#endif
#if (UseNotifications)
v1.MapNotificationEndpoints();
#endif
#if (UseGeo)
v1.MapPlaceEndpoints();
#endif
#if (UseTimeseries)
v1.MapReadingEndpoints();
#endif
#if (UseMarten)
v1.MapChecklistEndpoints();
#endif
#if (UseAi)
v1.MapAiEndpoints();
#endif
#if (UseAuth)
#if (UseIdentity)
v1.MapAuthEndpoints();
#endif
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();
#if (UseTenancy)
v1.MapOrganizationEndpoints();
v1.MapComplianceEndpoints();
#endif
#if (UseBilling)
v1.MapBillingEndpoints();
#endif

var admin = v1.MapGroup("/admin").WithTags("Admin");
#if (UseNotes)
admin.MapNoteAdminEndpoints();
#endif
admin.MapAuditAdminEndpoints();
#if (UseTenancy)
admin.MapOrganizationAdminEndpoints();
admin.MapApprovalAdminEndpoints();
#endif
#if (UseBilling)
admin.MapBillingAdminEndpoints();
#endif
#if (UseImpersonation)
admin.MapImpersonationAdminEndpoints();
#endif
#if (UseJobs)
admin.MapJobAdminEndpoints();
#endif
#if (UseIdentity)
admin.MapUserAdminEndpoints();
#endif
#if (UseNotifications)
admin.MapNotificationAdminEndpoints();
#endif
#if (UseSearch)
admin.MapSearchAdminEndpoints();
#endif
#if (UseAi)
admin.MapAiAdminEndpoints();
#endif
#endif
#if (UseRealtime)

app.MapRealtimeHub();
#endif
#if (UseMedia)

app.MapMediaPlaylists();
#endif
#if (UseGrpc)

app.MapGrpcApi();
#endif
#if (UseGraphql)

app.MapGraphQLApi();
#endif

#if (UseHangfire)
app.MapJobsDashboard();

#endif
#if (UseWeb)
// Last: index.html for every other path that is not the API's (docs/web.md).
app.MapWebAppFallback();

#endif
#if (UseStorage)
await app.PrepareStorageAsync();
#endif
await app.RunAsync();
