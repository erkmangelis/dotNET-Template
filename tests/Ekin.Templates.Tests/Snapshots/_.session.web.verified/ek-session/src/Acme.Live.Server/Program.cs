var builder = WebApplication.CreateBuilder(args);

builder.AddServerDefaults();
builder.AddObservability();
builder.AddPresence();

var app = builder.Build();

app.UseServerDefaults();
app.MapHealthEndpoints();
app.MapSessionEndpoint("/ws");
app.MapPresence("/presence");
// Last: index.html for every other path that is not the server's (docs/web.md).
app.MapWebAppFallback();

await app.RunAsync();
