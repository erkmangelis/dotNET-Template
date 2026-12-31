using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Asp.Versioning;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

namespace MyProject.Api.Infrastructure;

internal static class ApiDefaults
{
    /// <summary>Registers the services every endpoint relies on.</summary>
    public static WebApplicationBuilder AddApiDefaults(this WebApplicationBuilder builder)
    {
        var services = builder.Services;

        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

        services.AddOptions<ApiOptions>()
            .BindConfiguration(ApiOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<CorsSettings>()
            .BindConfiguration(CorsSettings.SectionName)
            .Validate(CorsSettings.AreValid, "Cors:AllowedOrigins must hold absolute http(s) origins without paths, and never '*'.")
            .ValidateOnStart();
        services.AddOptions<RateLimitingOptions>()
            .BindConfiguration(RateLimitingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<ForwardedHeadersSettings>()
            .BindConfiguration(ForwardedHeadersSettings.SectionName)
            .ValidateDataAnnotations()
            .Validate(ForwardedHeadersSettings.AreValid, "ForwardedHeaders:KnownNetworks must be CIDR ranges and KnownProxies must be IP addresses.")
            .ValidateOnStart();

        services.AddOptions<HostOptions>()
            .Configure<IOptions<ApiOptions>>((host, api) =>
                host.ShutdownTimeout = TimeSpan.FromSeconds(api.Value.ShutdownTimeoutSeconds));

        services.TryAddSingleton(TimeProvider.System);
#if (UseAuth)
        services.AddHttpContextAccessor();
        services.TryAddSingleton<ICurrentActor, HttpCurrentActor>();
#endif

        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Instance ??= $"{context.HttpContext.Request.Method} {context.HttpContext.Request.Path}";
            context.ProblemDetails.Extensions.TryAdd(
                "traceId",
                Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier);
            // In the caller's language (Accept-Language), when Resources/Messages has the text.
            Localization.Translate(context);
        });
        services.AddValidation();
        // Enums are names in JSON, in answers, in requests and in the OpenAPI document, so adding a
        // member or reordering them never changes what a client reads. Numbers are still accepted.
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        // Versions live in the URL (/v1, /v2). Responses list the versions an endpoint supports in
        // api-supported-versions and the deprecated ones in api-deprecated-versions.
        services.AddApiVersioning(options =>
            {
                options.DefaultApiVersion = new ApiVersion(1);
                options.ApiVersionReader = new UrlSegmentApiVersionReader();
                options.ReportApiVersions = true;
            })
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'V";
                options.SubstituteApiVersionInUrl = true;
            })
            // One OpenAPI document per version: /openapi/v1.json, /openapi/v2.json.
            .AddOpenApi(options => options.Document.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "MyProject API";
                return Task.CompletedTask;
            }));

        services.AddCors();
        services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>()
            .Configure<IOptions<CorsSettings>>((cors, settings) => cors.AddDefaultPolicy(policy =>
            {
                if (settings.Value.AllowedOrigins.Length > 0)
                {
                    policy.WithOrigins(settings.Value.AllowedOrigins).AllowAnyHeader().AllowAnyMethod();
                    if (settings.Value.AllowCredentials)
                    {
                        policy.AllowCredentials();
                    }
                }
            }));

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

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(PartitionByCaller);
            options.OnRejected = WriteRateLimitProblemAsync;
        });

        services.AddIdempotency();
        builder.AddLocalization();
        builder.AddFeatureFlags();

        return builder;
    }

    /// <summary>Adds the middleware in the order the services above expect.</summary>
    public static WebApplication UseApiDefaults(this WebApplication app)
    {
        var api = app.Services.GetRequiredService<IOptions<ApiOptions>>().Value;

        app.UseForwardedHeaders();
        // First, so error responses written further out are in the caller's language too.
        app.UseRequestLocalization();
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            // A malformed request (a missing query value, unreadable JSON) is the caller's fault: 400,
            // not 500. Outside Development the framework answers it before this; in Development it throws.
#if (UsePostgres)
            // So is text PostgreSQL cannot store, such as a NUL character in a JSON string.
            StatusCodeSelector = exception => exception switch
            {
                BadHttpRequestException bad => bad.StatusCode,
                _ when DatabaseErrors.IsInvalidText(exception) => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status500InternalServerError,
            },
#else
            StatusCodeSelector = exception => exception is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
#endif
        });
        app.UseStatusCodePages();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        if (api.UseHttpsRedirection)
        {
            app.UseHttpsRedirection();
        }

        app.UseSecurityHeaders();
#if (UseWeb)
        // Before authentication and rate limiting: the app's files are public and cheap to serve.
        app.UseWebApp();
#endif
        app.UseCors();
#if (UseAuth)
        app.UseAuthentication();
#if (UseIdentity)
        // Before authorization: a policy with several schemes replaces the result this check reads.
        app.UseBrowserSessionAntiforgery();
#endif
        app.UseAuthorization();
#if (UseImpersonation)
        // After authorization, whose policies may authenticate again: ended support sessions get 401 whatever the endpoint.
        app.UseImpersonationChecks();
#endif
#endif
        app.UseRateLimiter();
#if (UseCache)
        // After authentication: the default rules never serve a cached response to a request with credentials.
        app.UseOutputCache();
#endif
#if (UseTenancy)
        // After authorization and rate limiting, so only callers who may use the endpoint cost a lookup.
        app.UseTenantResolution();
#endif
        // After authentication and rate limiting, so keys belong to a caller and rejected requests store nothing.
        app.UseMiddleware<IdempotencyMiddleware>();

        if (api.ExposeOpenApi)
        {
#if (UseCache)
            // Building the document reflects over every endpoint, and it only changes on deploy.
            app.MapOpenApi().WithDocumentPerVersion().DisableRateLimiting().CacheOutput(CachePolicies.Shared);
#else
            app.MapOpenApi().WithDocumentPerVersion().DisableRateLimiting();
#endif
            app.MapScalarApiReference(options => options.AddDocuments(ApiVersions.Documents)).DisableRateLimiting();
        }

        return app;
    }

    private static RateLimitPartition<string> PartitionByCaller(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue;
        if (!options.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var key = userId is not null ? $"user:{userId}" : $"ip:{context.Connection.RemoteIpAddress}";

        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.PermitLimit,
            Window = TimeSpan.FromSeconds(options.WindowSeconds),
            QueueLimit = 0,
        });
    }

    private static async ValueTask WriteRateLimitProblemAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Detail = "The rate limit for this caller was reached. Try again later.",
            },
        });
    }
}
