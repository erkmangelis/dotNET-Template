var builder = WebApplication.CreateBuilder(args);

builder.AddServerDefaults();
builder.AddObservability();
builder.AddPresence();
#if (UsePostgres)
builder.AddDatabase();
#endif

var app = builder.Build();
#if (UsePostgres)
await app.MigrateDatabaseAsync();
#endif

app.UseServerDefaults();
app.MapHealthEndpoints();
app.MapSessionEndpoint("/ws");
app.MapPresence("/presence");
#if (UseTokenAuth)
if (app.Environment.IsDevelopment())
{
    app.MapDevelopmentTokens();
}
#endif
#if (UseWeb)
// Last: index.html for every other path that is not the server's (docs/web.md).
app.MapWebAppFallback();
#endif

await app.RunAsync();
