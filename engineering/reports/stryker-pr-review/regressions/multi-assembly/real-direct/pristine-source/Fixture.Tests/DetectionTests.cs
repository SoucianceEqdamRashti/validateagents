using Xunit;

namespace DetectionProbe;

public sealed class DetectionTests
{
    [Fact]
    public void Given_Sample_When_ComputeRuns_Then_ResultIsOne()
    {
        var result = Sample.Compute();

        Console.WriteLine("fixture:compute-completed");
        Assert.Equal(1, result);
    }
}
