using DeviceLab.Server.Reader;

namespace DeviceLab.Tests;

public class PathModelTests
{
    [Theory]
    [InlineData(1, 52.09, 32.09)]
    [InlineData(15, 78.28, 50.00)]
    [InlineData(30, 90.00, 30.00)]
    [InlineData(120, 50.00, 30.00)]
    public void At_ReturnsFigureEightPoint(long seq, double x, double y)
        => Assert.Equal((x, y), PathModel.At(seq));

    [Fact]
    public void At_RepeatsEveryPeriod()
        => Assert.Equal(PathModel.At(7), PathModel.At(7 + PathModel.Period));
}
