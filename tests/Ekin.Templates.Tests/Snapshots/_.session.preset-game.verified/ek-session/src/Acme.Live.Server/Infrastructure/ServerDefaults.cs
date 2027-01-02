using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Infrastructure;

internal static class ServerDefaults
{
    /// <summary>Registers settings, the protocol, sessions and rooms.</summary>
    public static WebApplicationBuilder AddServerDefaults(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

        services.AddOptions<ServerOptions>()
            .BindConfiguration(ServerOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(ServerOptions.AreValid, "Server:MessageBurst must be at least Server:MessagesPerSecond, and Server:AllowedOrigins must hold absolute http(s) origins without paths, never '*'.")
            .ValidateOnStart();
        services.AddOptions<RoomOptions>()
            .BindConfiguration(RoomOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<RoomTicketOptions>()
            .BindConfiguration(RoomTicketOptions.SectionName)
            .Validate(RoomTicketOptions.AreValid, "RoomTickets:Key must be empty (tickets off) or base64 of at least 32 bytes.")
            .ValidateOnStart();
        services.AddOptions<ForwardedHeadersSettings>()
            .BindConfiguration(ForwardedHeadersSettings.SectionName)
            .ValidateDataAnnotations()
            .Validate(ForwardedHeadersSettings.AreValid, "ForwardedHeaders:KnownNetworks must be CIDR ranges and KnownProxies must be IP addresses.")
            .ValidateOnStart();
        var auth = services.AddOptions<AuthOptions>()
            .BindConfiguration(AuthOptions.SectionName);
        if (builder.Environment.IsDevelopment())
        {
            auth.PostConfigure(DevelopmentTokens.UseRandomKeyWhenUnset);
        }

        auth.ValidateDataAnnotations()
            .Validate(AuthOptions.AreValid, "Set either Auth:Authority (an https URL) or Auth:SigningKey (base64, at least 32 bytes) with Auth:Issuer, and Auth:Audience.")
            .ValidateOnStart();
        services.AddOptions<HostOptions>()
            .Configure<IOptions<ServerOptions>>((host, server) =>
                host.ShutdownTimeout = TimeSpan.FromSeconds(server.Value.ShutdownTimeoutSeconds));
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ForwardedHeadersSettings>>((forwarded, settings) =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                forwarded.ForwardLimit = settings.Value.ForwardLimit;
                foreach (var network in settings.Value.KnownNetworks)
                {
                    forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
                }

                foreach (var proxy in settings.Value.KnownProxies)
                {
                    forwarded.KnownProxies.Add(IPAddress.Parse(proxy));
                }
            });

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ServerMetrics>();
        // The first codec is the default for clients that ask for no subprotocol.
        services.AddSingleton<JsonMessageCodec>();
        services.AddSingleton<IMessageCodec>(provider => provider.GetRequiredService<JsonMessageCodec>());
        services.AddSingleton<IMessageCodec, MessagePackMessageCodec>();
        services.AddSingleton<MessageCodecs>();
        services.AddSingleton<ConnectionLimiter>();
        services.AddSingleton<SessionRegistry>();
        services.AddSingleton<SessionHost>();
        services.AddSingleton<TokenValidator>();
        services.AddSingleton<MessageDispatcher>();
        services.AddSingleton<RoomRegistry>();
        services.AddSingleton<RoomTickets>();
        services.AddSingleton<IRoomGameFactory, DotsGameFactory>();
        // Register your own IRoomGate (before or after this) when clients must not open rooms by name.
        services.TryAddSingleton<IRoomGate, OpenRoomGate>();
        services.AddSingleton<DrainState>();
        services.AddHostedService<SessionReaper>();
        services.AddOptions<UdpOptions>()
            .BindConfiguration(UdpOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<UdpTransport>();
        services.AddHostedService(provider => provider.GetRequiredService<UdpTransport>());
        services.AddHostedService<GracefulShutdown>();

        return builder;
    }

    /// <summary>Adds the middleware in the order the services above expect.</summary>
    public static WebApplication UseServerDefaults(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseSecurityHeaders();
        if (app.Environment.IsDevelopment())
        {
            // The test page in wwwroot: open http://localhost:5090 and play against the server.
            app.UseDefaultFiles();
            app.UseStaticFiles();
        }

        app.UseWebSockets();
        return app;
    }
}
