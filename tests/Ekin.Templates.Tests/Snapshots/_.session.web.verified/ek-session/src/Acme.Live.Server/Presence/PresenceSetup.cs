namespace Acme.Live.Server.Presence;

internal static class PresenceSetup
{
    /// <summary>Presence for this server, from its own sessions and rooms.</summary>
    public static WebApplicationBuilder AddPresence(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<LocalPresence>();
        builder.Services.AddSingleton<IPresence>(provider => provider.GetRequiredService<LocalPresence>());
        return builder;
    }
}
