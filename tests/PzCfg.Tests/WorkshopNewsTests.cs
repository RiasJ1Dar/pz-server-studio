using System.Net;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

public class WorkshopNewsTests
{
    private const string Acf = """
        "AppWorkshop"
        {
        	"appid"		"108600"
        	"WorkshopItemsInstalled"
        	{
        		"111"
        		{
        			"size"		"8009049"
        			"timeupdated"		"1700000000"
        			"manifest"		"4296398096517476502"
        		}
        		"222" { "timeupdated" "1700000500" }
        	}
        	"WorkshopItemDetails"
        	{
        		"111"
        		{
        			"timeupdated"		"1800000000"
        			"latest_timeupdated"		"1800000000"
        		}
        	}
        }
        """;

    private static DateTime At(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;

    [Fact]
    public void TheVersionsOnTheDiskAreRead()
    {
        Assert.Equal(new Dictionary<string, DateTime> { ["111"] = At(1700000000), ["222"] = At(1700000500) }, WorkshopNews.ParseInstalled(Acf));
        Assert.Empty(WorkshopNews.ParseInstalled("broken { \"a\""));
        Assert.Equal(@"C:\s\steamapps\workshop\appworkshop_108600.acf", WorkshopNews.ListPath(DedicatedServer.WorkshopContentDir(@"C:\s")));
    }

    private sealed class FakeSteam : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Assert.Equal(WorkshopNews.Api, req.RequestUri!.ToString());
            Bodies.Add(Uri.UnescapeDataString(await req.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"response":{"result":1,"resultcount":2,"publishedfiledetails":[
                    {"publishedfileid":"111","result":1,"title":"Lift","time_updated":1700000900,"visibility":0},
                    {"publishedfileid":"333","result":9}]}}
                    """),
            };
        }
    }

    [Fact]
    public async Task OnlyTheNumbersAreSent()
    {
        var steam = new FakeSteam();
        using var http = new HttpClient(steam);
        var got = await WorkshopNews.AskAsync(http, ["111", "bad id", "333", "111"], TestContext.Current.CancellationToken);
        Assert.Equal(["itemcount=2&publishedfileids[0]=111&publishedfileids[1]=333"], steam.Bodies);
        Assert.Equal(new WorkshopDetails("111", "Lift", At(1700000900), false), got["111"]);
        Assert.True(got["333"].Gone);
        Assert.Empty(await WorkshopNews.AskAsync(http, [], TestContext.Current.CancellationToken));
        Assert.Single(steam.Bodies);
    }

    [Fact]
    public void ARunningServerKeepsTheVersionItWasStartedWith()
    {
        var shop = new Dictionary<string, WorkshopDetails> { ["1"] = new("1", "A", At(1000), false), ["2"] = new("2", null, null, true) };
        string Status(string id, long? disk, long? started) => WorkshopNews.Compare([id], shop,
            disk is null ? new() : new Dictionary<string, DateTime> { [id] = At(disk.Value) }, started is null ? null : At(started.Value)).Single().Status;
        Assert.Equal("current", Status("1", 1000, null));
        Assert.Equal("current", Status("1", 1000, 1500));
        Assert.Equal("restart", Status("1", 1000, 900)); // the files are new already, the server is not
        Assert.Equal("old", Status("1", 500, 1500));
        Assert.Equal("missing", Status("1", null, null));
        Assert.Equal("gone", Status("2", 500, null));
        Assert.Equal("unknown", Status("3", 500, null));
    }
}
