namespace DetectionProbe;

public static class Sample
{
    public static int Compute()
    {
        Console.WriteLine("fixture:compute-entered");
        Console.WriteLine($"fixture:application-pid={Environment.ProcessId}");
        return 1;
    }
}

public sealed class FixtureApplicationException : Exception
{
    public FixtureApplicationException() : base("The sample operation failed.") { }
}
