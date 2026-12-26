var builder = WebApplication.CreateBuilder(args);

builder.AddServerDefaults();
builder.AddObservability();

var app = builder.Build();

app.UseServerDefaults();
app.MapHealthEndpoints();
app.MapSessionEndpoint("/ws");

await app.RunAsync();
