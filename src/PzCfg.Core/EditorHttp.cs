namespace PzCfg.Core;

/// <summary>
/// Requests to the world editor's small HTTP server. It keeps only a few connections waiting and closes each one after
/// its answer, so the page's bursts (a dozen scripts, a screen of map tiles) and now and then a single request got lost
/// on the way. Here each request has its own connection, only a few start at a time, and a request that got no answer
/// at all is sent again. That is safe for a POST too: the editor answers whatever it has started, errors included, and
/// the lost ones never reached it (counted on the server's side). An answer cut in the middle is asked again only for a GET.
/// </summary>
public sealed class EditorHttp(HttpClient http, Func<bool>? alive = null)
{
    private const int Tries = 5;
    private readonly SemaphoreSlim _starting = new(4);

    /// <summary>Sends what <paramref name="make"/> builds (called again for each try) and reads the whole answer.</summary>
    public async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct = default)
    {
        for (var i = 1; ; i++)
        {
            var req = make();
            req.Headers.ConnectionClose = true;
            var answered = false;
            HttpResponseMessage? r = null;
            try
            {
                r = await StartAsync(req, ct);
                answered = true;
                await r.Content.LoadIntoBufferAsync(ct);
                return r;
            }
            catch (HttpRequestException) when (i < Tries && (!answered || req.Method == HttpMethod.Get) && alive?.Invoke() != false)
            {
                r?.Dispose();
                await Task.Delay(40 << i, ct);
            }
        }
    }

    private async Task<HttpResponseMessage> StartAsync(HttpRequestMessage req, CancellationToken ct)
    {
        await _starting.WaitAsync(ct);
        Task<HttpResponseMessage> sent;
        try
        {
            sent = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            // A long answer (a build, a big picture) must not hold up the others: by then its connection is taken.
            await Task.WhenAny(sent, Task.Delay(250, CancellationToken.None));
        }
        finally { _starting.Release(); }
        return await sent;
    }
}
