using BenchmarkDotNet.Attributes;

namespace ZenPredicator.Benchmarks;

[MemoryDiagnoser]
public class SteadyStateBenchmarks : IDisposable
{
    private readonly SqlCases _sql = new();
    private Workload _item = null!;
    private int _tenant = 1;

    public IEnumerable<string> Cases => _sql.All().Select(w => w.Key);

    [ParamsSource(nameof(Cases))]
    public string Case { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _item = _sql.All().Single(w => w.Key == Case);
        _item.Validate();
    }

    [Benchmark]
    public void Execute()
    {
        _tenant = 3 - _tenant;
        _item.Execute(_tenant);
    }

    [GlobalCleanup]
    public void Check()
    {
        _item.Check(_tenant);
        Dispose();
    }

    public void Dispose()
    {
        _sql.Dispose();
        GC.SuppressFinalize(this);
    }
}
