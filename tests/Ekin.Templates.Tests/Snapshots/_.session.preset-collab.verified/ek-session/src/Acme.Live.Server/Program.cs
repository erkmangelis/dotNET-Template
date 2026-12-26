var builder = WebApplication.CreateBuilder(args);

builder.AddServerDefaults();
builder.AddObservability();
builder.AddPresence();
builder.AddDatabase();

var app = builder.Build();
await app.MigrateDatabaseAsync();

app.UseServerDefaults();
app.MapHealthEndpoints();
app.MapSessionEndpoint("/ws");
app.MapPresence("/presence");
if (app.Environment.IsDevelopment())
{
    app.MapDevelopmentTokens();
}

await app.RunAsync();
