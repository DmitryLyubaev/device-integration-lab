using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace DeviceLab.Tests;

public class DemoEndpointTests
{
    [Fact]
    public async Task Emit_AppendsReadingsAndReturnsLatest()
    {
        await using var lab = new LabFactory();
        var client = lab.CreateClient();

        var response = await client.PostAsync("/demo/emit?count=3", null);

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, body.GetProperty("latestSeq").GetInt64());
        Assert.Equal(3, lab.Log.LatestSeq);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task Emit_RejectsCountOutOfRange(int count)
    {
        await using var lab = new LabFactory();
        var response = await lab.CreateClient().PostAsync($"/demo/emit?count={count}", null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, lab.Log.LatestSeq);
    }

    [Fact]
    public async Task Config_ReportsManualModeAndWindow()
    {
        await using var lab = new LabFactory();
        var config = await lab.CreateClient().GetFromJsonAsync<JsonElement>("/demo/config");

        Assert.Equal("reader-01", config.GetProperty("deviceId").GetString());
        Assert.Equal("Manual", config.GetProperty("mode").GetString());
        Assert.Equal(5, config.GetProperty("ratePerSecond").GetDouble());
        Assert.Equal(50, config.GetProperty("replayWindow").GetInt32());
    }

    [Fact]
    public async Task Path_ReturnsOnePeriod()
    {
        await using var lab = new LabFactory();
        var path = await lab.CreateClient().GetFromJsonAsync<JsonElement[]>("/demo/path");

        Assert.NotNull(path);
        Assert.Equal(120, path.Length);
        var p15 = path[14];
        Assert.Equal(15, p15.GetProperty("seq").GetInt64());
        Assert.Equal(78.28, p15.GetProperty("x").GetDouble());
        Assert.Equal(50.00, p15.GetProperty("y").GetDouble());
    }

    [Fact]
    public async Task ManualMode_EmitsNothingOnItsOwn()
    {
        await using var lab = new LabFactory();
        _ = lab.CreateClient(); // starts the host, including the reader loop
        Assert.Equal(0, lab.Log.LatestSeq);
    }

    [Fact]
    public async Task Reader_EmitNext_UsesPathModel()
    {
        await using var lab = new LabFactory();
        _ = lab.CreateClient();

        var reading = lab.Reader.EmitNext();

        Assert.Equal(1, reading.Seq);
        Assert.Equal((52.09, 32.09), (reading.X, reading.Y));
    }
}
