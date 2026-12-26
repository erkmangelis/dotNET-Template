#if (UseRedisPresence)
using StackExchange.Redis;

#endif
namespace MyProject.Server.Presence;

internal static class PresenceSetup
{
#if (UseRedisPresence)
    /// <summary>Presence for every server instance, kept in Redis (or Valkey) at <c>ConnectionStrings:Presence</c>.</summary>
#else
    /// <summary>Presence for this server, from its own sessions and rooms.</summary>
#endif
    public static WebApplicationBuilder AddPresence(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<LocalPresence>();
#if (UseRedisPresence)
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
#else
        builder.Services.AddSingleton<IPresence>(provider => provider.GetRequiredService<LocalPresence>());
#endif
        return builder;
    }
}
