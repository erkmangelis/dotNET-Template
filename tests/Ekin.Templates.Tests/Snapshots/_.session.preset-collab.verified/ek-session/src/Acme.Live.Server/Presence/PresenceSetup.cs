using StackExchange.Redis;

namespace Acme.Live.Server.Presence;

internal static class PresenceSetup
{
    /// <summary>Presence for every server instance, kept in Redis (or Valkey) at <c>ConnectionStrings:Presence</c>.</summary>
    public static WebApplicationBuilder AddPresence(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<LocalPresence>();
        builder.Services.AddOptions<PresenceOptions>()
            .BindConfiguration(PresenceOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        var connectionString = builder.Configuration.GetConnectionString("Presence")
            ?? throw new InvalidOperationException("Set ConnectionStrings:Presence (see .env.example).");
        // Connects in the background and reconnects by itself: a Redis that is down at start does not stop the server.
        builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var configuration = ConfigurationOptions.Parse(connectionString);
            configuration.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(configuration);
        });
        builder.Services.AddSingleton<RedisPresence>();
        builder.Services.AddSingleton<IPresence>(provider => provider.GetRequiredService<RedisPresence>());
        builder.Services.AddHostedService(provider => provider.GetRequiredService<RedisPresence>());
        return builder;
    }
}
