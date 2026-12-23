using System.Net;
using System.Net.Sockets;
using System.Text;
using PzCfg.Core;

namespace PzCfg.Tests;

public class EditorHttpTests
{
    /// <summary>A server that hangs up on the first <paramref name="lost"/> connections and answers the rest, like a busy editor.</summary>
    private static (TcpListener Listener, Func<int> Seen) Serve(int lost)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start(200);
        var seen = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var c = await l.AcceptTcpClientAsync();
                    var n = Interlocked.Increment(ref seen);
                    _ = Task.Run(async () =>
                    {
                        using var _ = c;
                        var s = c.GetStream();
                        var text = "";
                        var buf = new byte[4096];
                        while (!text.Contains("\r\n\r\n") && await s.ReadAsync(buf) is > 0 and var k) text += Encoding.ASCII.GetString(buf, 0, k);
                        if (n <= lost) return;
                        await s.WriteAsync("HTTP/1.0 200 OK\r\nContent-Length: 2\r\n\r\nok"u8.ToArray());
                    });
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        });
        return (l, () => Volatile.Read(ref seen));
    }

    private static Func<HttpRequestMessage> To(TcpListener l, HttpMethod m) =>
        () => new HttpRequestMessage(m, $"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}/x")
        {
            Content = m == HttpMethod.Post ? new StringContent("{}") : null,
        };

    [Fact]
    public async Task ALostRequestIsSentAgainWithItsBody()
    {
        using var http = new HttpClient();
        var editor = new EditorHttp(http);
        var (l, seen) = Serve(lost: 2);
        using (l)
        {
            using var r = await editor.SendAsync(To(l, HttpMethod.Get), TestContext.Current.CancellationToken);
            Assert.Equal("ok", await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(3, seen());
        }
        var (p, posts) = Serve(lost: 1);
        using (p)
        {
            using var r = await editor.SendAsync(To(p, HttpMethod.Post), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(2, posts());
        }
        // The editor has ended: no use asking.
        var (d, dead) = Serve(lost: 9);
        using (d)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => new EditorHttp(http, () => false).SendAsync(To(d, HttpMethod.Post), TestContext.Current.CancellationToken));
            Assert.Equal(1, dead());
        }
    }

    [Fact]
    public async Task ABurstOfRequestsIsAnswered()
    {
        using var http = new HttpClient();
        var editor = new EditorHttp(http);
        var (l, _) = Serve(lost: 0);
        using (l)
        {
            var all = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => editor.SendAsync(To(l, HttpMethod.Get), TestContext.Current.CancellationToken)));
            Assert.All(all, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        }
    }
}
