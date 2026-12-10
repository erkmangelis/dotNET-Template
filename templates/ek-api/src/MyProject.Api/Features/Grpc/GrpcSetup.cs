using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MyProject.Api.Features.Grpc;

/// <summary>gRPC settings, bound from the <c>Grpc</c> section.</summary>
internal sealed class GrpcSettings
{
    public const string SectionName = "Grpc";

    /// <summary>
    /// The port that speaks HTTP/2 without TLS (h2c), for gRPC. Kestrel cannot tell HTTP/1.1 from
    /// HTTP/2 on one port without TLS, so gRPC gets a port of its own; listen on it by adding it to
    /// <c>ASPNETCORE_HTTP_PORTS</c> (compose and the Dockerfile do).
    /// </summary>
    public int Port { get; init; } = 8081;
}

internal static class GrpcSetup
{
    private const string GrpcHealthCheck = "grpc";

    public static WebApplicationBuilder AddGrpcApi(this WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection(GrpcSettings.SectionName).Get<GrpcSettings>() ?? new GrpcSettings();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(listen =>
        {
            // Applies to the ports from ASPNETCORE_HTTP_PORTS or --urls too.
            if (listen.IPEndPoint?.Port == settings.Port)
            {
                listen.Protocols = HttpProtocols.Http2;
            }
        }));

        builder.Services.AddGrpc(options =>
        {
            // The same limit as Kestrel's request body limit, for each message.
            options.MaxReceiveMessageSize = 1024 * 1024;
            options.EnableDetailedErrors = builder.Environment.IsDevelopment();
        });
        // grpc.health.v1, answered from the readiness checks, for gRPC load balancers and probes. The
        // untagged "grpc" check keeps the answer SERVING when the app has no readiness checks at all.
        builder.Services.AddGrpcHealthChecks(options => options.Services.Map(
                string.Empty,
                check => check.Name == GrpcHealthCheck || check.Tags.Contains(Observability.ReadyTag)))
            .AddCheck(GrpcHealthCheck, () => HealthCheckResult.Healthy());
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddGrpcReflection();
        }

        return builder;
    }

    public static WebApplication MapGrpcApi(this WebApplication app)
    {
#if (UseTenancy)
        // Organizations work as on /v1/notes: the X-Organization-Id metadata entry, or the caller's personal one.
        app.MapGrpcService<NotesGrpcService>().RequireOrganization();
#else
        app.MapGrpcService<NotesGrpcService>();
#endif
        app.MapGrpcHealthChecksService().DisableRateLimiting();
        if (app.Environment.IsDevelopment())
        {
            // Lets grpcurl and Postman list the services without the .proto file; never in production.
            app.MapGrpcReflectionService();
        }

        return app;
    }
}
