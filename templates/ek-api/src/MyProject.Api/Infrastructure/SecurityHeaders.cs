namespace MyProject.Api.Infrastructure;

internal static class SecurityHeaders
{
#if (UseHangfire)
    // The API returns JSON only, so the strictest policy fits. The Scalar UI and the jobs dashboard
    // need scripts and styles.
#else
    // The API returns JSON only, so the strictest policy fits. The Scalar UI needs scripts and styles.
#endif
    private const string ApiContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
#if (UseWeb)

    // The web app in wwwroot: its own scripts, styles, images and fonts, no inline script, calls to
    // its own origin only (fetch, WebSockets and server-sent events). Loosen one directive at a time
    // when the app needs it, for example img-src for pictures from your storage's host (docs/web.md).
    private const string AppContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; " +
        "connect-src 'self'; media-src 'self' blob:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";
#endif

    /// <summary>Adds response headers that stop browsers from sniffing, framing or leaking the API.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                headers["Cross-Origin-Resource-Policy"] = "same-origin";
                headers["Permissions-Policy"] = "camera=(), geolocation=(), microphone=(), payment=(), usb=()";
#if (UseHangfire)
                if (!context.Request.Path.StartsWithSegments("/scalar") && !context.Request.Path.StartsWithSegments(JobsSetup.DashboardPath))
#else
                if (!context.Request.Path.StartsWithSegments("/scalar"))
#endif
                {
#if (UseWeb)
                    headers.ContentSecurityPolicy = IsApi(context.Request.Path) ? ApiContentSecurityPolicy : AppContentSecurityPolicy;
#else
                    headers.ContentSecurityPolicy = ApiContentSecurityPolicy;
#endif
                }

                return Task.CompletedTask;
            });

            await next(context);
        });
#if (UseWeb)

    /// <summary>The API's own paths. Everything else belongs to the web app.</summary>
    public static bool IsApi(PathString path)
    {
        if (IsVersionSegment(path) || path.StartsWithSegments("/health") || path.StartsWithSegments("/openapi"))
        {
            return true;
        }
#if (UseMonitoring)

        if (path.StartsWithSegments(Observability.PrometheusPath))
        {
            return true;
        }
#endif
#if (UseMedia)

        if (path.StartsWithSegments("/media-playlists"))
        {
            return true;
        }
#endif
#if (UseGraphql)

        if (path.StartsWithSegments("/graphql"))
        {
            return true;
        }
#endif

        return false;
    }

    /// <summary>Any <c>/v{n}</c> path is the API's, also a version that does not exist, so it answers 404 and never the web app.</summary>
    private static bool IsVersionSegment(PathString path)
    {
        var value = path.Value;
        if (value is null || value.Length < 3 || value[1] is not ('v' or 'V'))
        {
            return false;
        }

        var end = value.IndexOf('/', 2);
        var segment = end < 0 ? value.AsSpan(2) : value.AsSpan(2, end - 2);
        return segment.Length > 0 && int.TryParse(segment, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
    }
#endif
}
