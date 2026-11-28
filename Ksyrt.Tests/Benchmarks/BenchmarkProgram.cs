using BenchmarkDotNet.Running;

namespace Ksyrt.Tests.Benchmarks;

/// <summary>
/// The test assembly's entry point, which runs the BenchmarkDotNet suites:
/// <c>dotnet run -c Release --project Ksyrt.Tests -- --filter '*'</c>. The test runner never
/// calls it.
/// </summary>
public static class BenchmarkProgram
{
    /// <summary>Runs the suites the arguments select.</summary>
    public static void Main(string[] args) => BenchmarkSwitcher.FromAssembly(typeof(BenchmarkProgram).Assembly).Run(args);
}
