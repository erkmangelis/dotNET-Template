namespace Acme.Live.Server.Infrastructure;

/// <summary>
/// Serves the web app built from <c>web/</c> into <c>wwwroot</c>, in every environment: its files,
/// and <c>index.html</c> for every other GET that is not the server's own path, so a link into the
/// app (<c>/play/abc</c>) opens it. See docs/web.md.
/// </summary>
internal static class WebApp
{
    /// <summary>Vite's output folder for hashed files: their names change with their content.</summary>
    private const string AssetsPath = "/assets";

    /// <summary>The server's own paths. A request under one never gets the page.</summary>
    private static readonly string[] _serverPaths = ["/ws", "/health", "/presence", "/dev", "/metrics"];

    public static WebApplication UseWebApp(this WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                // A new build gets new names, so a hashed file can be kept for good. Everything else
                // (index.html) is checked on every visit, so a deploy shows at once.
                context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments(AssetsPath)
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
            },
        });
        return app;
    }

    /// <summary>Maps the fallback last, after every other endpoint.</summary>
    public static WebApplication MapWebAppFallback(this WebApplication app)
    {
        app.MapFallback(async context =>
        {
            var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
            if (IsServerPath(context.Request.Path) || IsMissingFile(context.Request.Path) || !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) || !index.Exists)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.SendFileAsync(index, context.RequestAborted);
        });
        return app;
    }

    public static bool IsServerPath(PathString path) =>
        _serverPaths.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A file that is not there: anything under <c>/assets</c>, or a last segment with an extension
    /// (<c>/favicon.png</c>). The page in its place would be a <c>200 text/html</c> that the browser
    /// refuses to run as a script or show as an image, as for a hashed file of an earlier build in a
    /// tab left open during a deploy. A 404 says what happened. App routes have no extension.
    /// </summary>
    public static bool IsMissingFile(PathString path) =>
        path.StartsWithSegments(AssetsPath) || Path.HasExtension(path.Value ?? "");
}
