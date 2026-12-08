using System.Runtime;

namespace HemodinksAPI.Tests;

// #475: a suíte caiu de 30,5 para 15,5 min com o GC de servidor (csproj) e maxParallelThreads 2x (xunit.runner.json).
// Sem o GC de servidor, as pausas de coleta das muitas APIs em memória voltam a travar as classes em paralelo.
public sealed class TestSuitePerformanceSettingsTests
{
    [Fact]
    public void TestHost_UsesServerGarbageCollector() => Assert.True(GCSettings.IsServerGC);
}
