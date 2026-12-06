namespace DeviceLab.Server.Reader;

/// <summary>
/// A repeatable figure-eight on a 100 x 60 m floor. Each sequence number always maps to the
/// same position, so tests and the viewer can compute the expected point for any reading.
/// </summary>
public static class PathModel
{
    public const int Period = 120;

    public static (double X, double Y) At(long seq)
    {
        var theta = 2 * Math.PI * (seq % Period) / Period;
        var x = 50 + 40 * Math.Sin(theta);
        var y = 30 + 20 * Math.Sin(2 * theta);
        return (Round(x), Round(y));
    }

    private static double Round(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
