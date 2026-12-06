using DeviceLab.Server.Reader;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DeviceLab.BrowserTests;

/// <summary>The whole app on a real Kestrel port so a real browser can reach it.</summary>
public sealed class KestrelLab : WebApplicationFactory<Program>
{
    private readonly ReaderMode _mode;

    public KestrelLab(ReaderMode mode = ReaderMode.Manual)
    {
        _mode = mode;
        UseKestrel(0);
        StartServer();
        Http = CreateClient();
    }

    public Uri BaseAddress => ClientOptions.BaseAddress;

    public HttpClient Http { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.UseSetting("Reader:Mode", _mode.ToString());

    public async Task EmitAsync(int count)
        => (await Http.PostAsync($"/demo/emit?count={count}", null)).EnsureSuccessStatusCode();
}
