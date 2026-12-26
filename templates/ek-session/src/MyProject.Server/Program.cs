var builder = WebApplication.CreateBuilder(args);

builder.AddServerDefaults();
builder.AddObservability();

var app = builder.Build();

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
