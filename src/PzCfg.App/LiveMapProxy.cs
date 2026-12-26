using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Web.WebView2.Core;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>
/// Serves LiveMap's page at https://pzcfg.app/livemap/ by passing each request to the service with its token added,
/// as <see cref="WorldEditorProxy"/> does for the world editor: the token never reaches the page.
/// </summary>
public sealed class LiveMapProxy(LiveMapHost host)
{
    public const string Prefix = "/livemap/";

    // The service's own policy, but shown in a frame of this app (its own answer forbids any frame).
    private const string Csp = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; "
                               + "frame-ancestors 'self'; base-uri 'none'; form-action 'self'";

    private static readonly string[] PassResponse = ["Content-Type", "Cache-Control", "ETag", "Last-Modified"];

    public static bool Handles(string absolutePath) => absolutePath == "/livemap" || absolutePath.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>What the page may ask: everything a phone may. Stopping the service and the like is the app's own business.</summary>
    public static bool Allowed(string rest) =>
        !('/' + string.Join('/', Uri.UnescapeDataString(rest).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)) + '/').Contains("/api/host/", StringComparison.OrdinalIgnoreCase);

    public async void Serve(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        using var deferral = e.GetDeferral();
        try { e.Response = await ServeCoreAsync(core, e.Request); }
        catch (Exception ex) when (ex is LiveMapException or HttpRequestException or IOException or InvalidOperationException or OperationCanceledException)
        {
            e.Response = Text(core, 502, "Bad Gateway", "LiveMap: " + ex.Message);
        }
    }

    private static CoreWebView2WebResourceResponse Text(CoreWebView2 core, int code, string reason, string text) =>
        core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(text)), code, reason, "Content-Type: text/plain; charset=utf-8\nCache-Control: no-store");

    private async Task<CoreWebView2WebResourceResponse> ServeCoreAsync(CoreWebView2 core, CoreWebView2WebResourceRequest req)
    {
        var uri = new Uri(req.Uri);
        if (uri.AbsolutePath == "/livemap") return core.Environment.CreateWebResourceResponse(null, 308, "Permanent Redirect", "Location: " + Prefix + uri.Query);
        var rest = uri.AbsolutePath[Prefix.Length..];
        if (!Allowed(rest)) return Text(core, 403, "Forbidden", "LiveMap: not for the page");
        var method = new HttpMethod(req.Method);
        HttpContent? body = null;
        if (method == HttpMethod.Post)
        {
            var ms = new MemoryStream();
            if (req.Content is { } stream) await stream.CopyToAsync(ms);
            ms.Position = 0;
            body = new StreamContent(ms);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        else if (method != HttpMethod.Get) return Text(core, 405, "Method Not Allowed", "");

        using var r = await host.SendAsync(method, rest + uri.Query, body);
        var bytes = await r.Content.ReadAsByteArrayAsync();
        var headers = new StringBuilder();
        foreach (var name in PassResponse)
        {
            if (r.Content.Headers.TryGetValues(name, out var v) || r.Headers.TryGetValues(name, out v))
                headers.Append(name).Append(": ").Append(string.Join(", ", v)).Append('\n');
        }
        if (r.Content.Headers.ContentType?.MediaType == "text/html") headers.Append("Content-Security-Policy: ").Append(Csp).Append('\n');
        headers.Append("X-Content-Type-Options: nosniff");
        return core.Environment.CreateWebResourceResponse(new MemoryStream(bytes), (int)r.StatusCode, r.ReasonPhrase ?? "", headers.ToString());
    }
}
