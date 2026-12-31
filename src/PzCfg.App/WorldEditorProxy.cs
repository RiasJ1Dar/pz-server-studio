// Reference code: the configurator's WebView2 serves the world editor's page at https://pzcfg.app/worlded/
// by passing each request to the editor's local server with the token added. The page stays on the host's own origin,
// so there is no mixed content, NavigationStarting needs no exception, and the token never reaches the page.
// Contract: docs/INTEGRATION.md. Fits PzCfg.App (WPF + Microsoft.Web.WebView2).

using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using PzCfg.Core;

namespace PzCfg.App;

public sealed class WorldEditorProxy(WorldEditorHost host)
{
    public const string Prefix = "/worlded/";

    // the editor's page uses inline handlers and an inline <script> with its texts; images come as blob: and data:
    private const string Csp = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; "
                               + "img-src 'self' data: blob:; connect-src 'self'; frame-ancestors 'self'";

    private static readonly string[] PassResponse = ["Content-Type", "Cache-Control", "ETag", "Last-Modified", "Content-Range", "Accept-Ranges"];

    /// <summary>True for paths this proxy answers: /worlded and everything under /worlded/.</summary>
    public static bool Handles(string absolutePath) =>
        absolutePath == "/worlded" || absolutePath.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>The editor turned an old map into a B42 mod: the "World" page can offer it to the server.</summary>
    public Action? Converted { get; init; }
    private string? _converted;  // the answer told about: the page may ask for the same one again

    private void TellConverted(byte[] answer)
    {
        try
        {
            if (JsonNode.Parse(answer) is not JsonObject j || j["state"]?.GetValue<string>() != "done") return;
            if (_converted != (_converted = j["started"]?.ToJsonString() ?? "")) Converted?.Invoke();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }  // not an answer this app knows
    }

    /// <summary>
    /// Call from WebResourceRequested when <see cref="Handles"/> is true:
    /// <code>if (WorldEditorProxy.Handles(path)) _worlded.Serve(core, e); else ...</code>
    /// </summary>
    public async void Serve(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        using var deferral = e.GetDeferral();
        try
        {
            e.Response = await ServeCoreAsync(core, e.Request);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
        {
            var text = "World editor is not available: " + ex.Message;
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(text)), 502, "Bad Gateway",
                "Content-Type: text/plain; charset=utf-8\nCache-Control: no-store");
        }
    }

    private async Task<CoreWebView2WebResourceResponse> ServeCoreAsync(CoreWebView2 core, CoreWebView2WebResourceRequest req)
    {
        var uri = new Uri(req.Uri);
        if (uri.AbsolutePath == "/worlded")  // relative URLs in the page need the trailing slash
            return core.Environment.CreateWebResourceResponse(null, 308, "Permanent Redirect", "Location: " + Prefix + uri.Query);

        var rest = uri.AbsolutePath[Prefix.Length..] + uri.Query;  // "", "static/app.js", "api/info", "tile/2/3/4.png?..."
        var method = new HttpMethod(req.Method);
        HttpContent? body = null;
        if (req.Content is { } stream && method != HttpMethod.Get && method != HttpMethod.Head)
        {
            var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            body = new StreamContent(ms);
        }
        string? lang = null;
        foreach (var h in req.Headers)
        {
            if (h.Key.Equals(WorldEditorHost.LangHeader, StringComparison.OrdinalIgnoreCase)) lang = h.Value;
            else if (body is not null && h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                body.Headers.ContentType = MediaTypeHeaderValue.Parse(h.Value);
        }

        using var r = await host.SendAsync(method, rest, body, lang);
        var bytes = await r.Content.ReadAsByteArrayAsync();  // tiles and previews are small; a stream could outlive the response
        if (r.IsSuccessStatusCode && uri.AbsolutePath == Prefix + "api/mod_convert_status") TellConverted(bytes);
        var headers = new StringBuilder();
        foreach (var name in PassResponse)
        {
            if (r.Content.Headers.TryGetValues(name, out var v) || r.Headers.TryGetValues(name, out v))
                headers.Append(name).Append(": ").Append(string.Join(", ", v)).Append('\n');
        }
        if (r.Content.Headers.ContentType?.MediaType == "text/html")
            headers.Append("Content-Security-Policy: ").Append(Csp).Append('\n');
        headers.Append("X-Content-Type-Options: nosniff");
        return core.Environment.CreateWebResourceResponse(new MemoryStream(bytes), (int)r.StatusCode,
            r.ReasonPhrase ?? "", headers.ToString());
    }
}
