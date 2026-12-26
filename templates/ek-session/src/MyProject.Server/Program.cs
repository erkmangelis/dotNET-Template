var builder = WebApplication.CreateBuilder(args);

builder.AddServerDefaults();
builder.AddObservability();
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
#if (UseTokenAuth)
if (app.Environment.IsDevelopment())
{
    app.MapDevelopmentTokens();
}
#endif

await app.RunAsync();
