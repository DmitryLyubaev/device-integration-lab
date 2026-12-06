namespace DeviceLab.Server.Reader;

public enum ReaderMode
{
    /// <summary>Emits on a timer at <see cref="ReaderOptions.RatePerSecond"/>.</summary>
    Timer,

    /// <summary>Emits only when asked (tests and scripted demos).</summary>
    Manual,
}

public sealed class ReaderOptions
{
    public const string Section = "Reader";

    public string DeviceId { get; set; } = "reader-01";
    public ReaderMode Mode { get; set; } = ReaderMode.Timer;
    public double RatePerSecond { get; set; } = 5;
}
