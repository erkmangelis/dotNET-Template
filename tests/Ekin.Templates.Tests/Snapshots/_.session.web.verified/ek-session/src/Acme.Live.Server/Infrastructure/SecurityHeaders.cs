namespace Acme.Live.Server.Infrastructure;

internal static class SecurityHeaders
{
    // Health answers and errors need nothing. The web app gets its own scripts, styles, images and
    // fonts, and calls and a WebSocket back to this server only; no inline script. Loosen one
    // directive at a time when the app needs it (docs/web.md).
    private const string StrictPolicy = "default-src 'none'; frame-ancestors 'none'";
    private const string PagePolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; " +
        "connect-src 'self'; media-src 'self' blob:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    /// <summary>Adds response headers that stop browsers from sniffing, framing or leaking the server's answers.</summary>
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
                headers.ContentSecurityPolicy = context.Response.ContentType?.StartsWith("text/html", StringComparison.Ordinal) == true
                    ? PagePolicy
                    : StrictPolicy;
                return Task.CompletedTask;
            });

            await next(context);
        });
}
