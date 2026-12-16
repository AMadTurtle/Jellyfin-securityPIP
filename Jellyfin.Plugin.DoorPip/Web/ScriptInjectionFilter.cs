using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DoorPip.Web;

/// <summary>Adds the popup script to Jellyfin's page as it is served. No file on disk is changed.</summary>
public sealed class ScriptInjectionFilter : IStartupFilter
{
    private const string Marker = "DoorPip/client.js";
    private readonly ILogger<ScriptInjectionFilter> _logger;

    public ScriptInjectionFilter(ILogger<ScriptInjectionFilter> logger)
    {
        _logger = logger;
    }

    public static string Inject(string html, string version)
    {
        var at = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return at < 0 || html.Contains(Marker, StringComparison.Ordinal)
            ? html
            : html.Insert(at, "<script defer src=\"../" + Marker + "?v=" + version + "\"></script>");
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(InvokeAsync);
        next(app);
    };

    private static bool IsIndex(HttpRequest request)
    {
        var path = request.Path.Value;
        return HttpMethods.IsGet(request.Method)
            && path is not null
            && (path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase));
    }

    private async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!IsIndex(context.Request) || !Plugin.Config.EnableWeb)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        // Ask for the full, uncompressed page so it can be edited.
        context.Request.Headers.Remove("Accept-Encoding");
        context.Request.Headers.Remove("If-None-Match");
        context.Request.Headers.Remove("If-Modified-Since");
        context.Request.Headers.Remove("Range");

        var response = context.Response;
        var original = response.Body;
        using var buffer = new MemoryStream();
        response.Body = buffer;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            response.Body = original;
        }

        var bytes = buffer.ToArray();
        var isPage = response.StatusCode == StatusCodes.Status200OK
            && response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true
            && response.Headers.ContentEncoding.Count == 0;
        if (isPage && !response.HasStarted)
        {
            var version = Plugin.Instance?.Version.ToString() ?? "0";
            bytes = Encoding.UTF8.GetBytes(Inject(Encoding.UTF8.GetString(bytes), version));
            response.Headers.Remove("ETag");
            response.Headers.Remove("Last-Modified");
            response.Headers.CacheControl = "no-cache";
            response.ContentLength = bytes.Length;
            _logger.LogDebug("[DoorPip] Added the popup script to the web page");
        }

        if (bytes.Length > 0)
        {
            await original.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
        }
    }
}
