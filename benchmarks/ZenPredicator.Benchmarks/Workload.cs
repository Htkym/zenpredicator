using System.Diagnostics;

namespace ZenPredicator.Benchmarks;

internal abstract class Workload(string id, string method)
{
    public string Id { get; } = id;
    public string Method { get; } = method;
    public string Key => Id + "/" + Method;
    public abstract void Execute(int tenant);
    public abstract void Check(int tenant);

    public static Workload Create<T>(string id, string method, Func<int, T> run, Action<int, T> check) =>
        new Workload<T>(id, method, run, check);

    public void Validate()
    {
        foreach (var tenant in new[] { 1, 2 })
        {
            Execute(tenant);
            Check(tenant);
        }
    }

    public Sample Measure(int count, bool percentiles = false)
    {
        var latency = percentiles ? new long[count] : null;
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            long call = percentiles ? Stopwatch.GetTimestamp() : 0;
            Execute(1 + (i & 1));
            if (latency is not null)
            {
                latency[i] = Stopwatch.GetTimestamp() - call;
                Check(1 + (i & 1));
            }
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(1 + ((count - 1) & 1));
        return new Sample(count, elapsed.TotalNanoseconds, bytes, latency);
    }

    public int Calibrate()
    {
        double warmupNs = 0;
        Span<int> recent = stackalloc int[5];
        int batches = 0;
        int count = 128;
        do
        {
            var sample = Measure(count);
            warmupNs += sample.TotalNs;
            count = (int)Math.Clamp(50_000_000 / Math.Max(1, sample.Mean), 16, 1 << 24) & ~1;
            recent[batches++ % recent.Length] = count;
        }
        while (batches < recent.Length || warmupNs < 500_000_000);
        recent.Sort();
        return recent[recent.Length / 2];
    }
}

internal sealed class Workload<T>(string id, string method, Func<int, T> run, Action<int, T> check) : Workload(id, method)
{
    private T _last = default!;

    public override void Execute(int tenant) => _last = run(tenant);

    public override void Check(int tenant)
    {
        try
        {
            check(tenant, _last);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"{Key} failed for tenant {tenant}.", e);
        }
    }
}

internal readonly record struct Sample(int Count, double TotalNs, long TotalBytes, long[]? Latencies = null, long? ManagedBytes = null)
{
    public double Mean => TotalNs / Count;
    public double Bytes => (double)TotalBytes / Count;

    public void Print(string id, string method, int pair, int position, double? processMs = null)
    {
        if (Latencies is not null)
            Array.Sort(Latencies);
        var latency = Latencies;
        double? Percentile(int percentile) => latency is null ? null :
            latency[(latency.Length * percentile + 99) / 100 - 1] * (1e9 / Stopwatch.Frequency);
        Program.Results.WriteLine($"{id}\t{method}\t{pair}\t{position}\t{Mean:F4}\t{Bytes:F4}\t{Percentile(50):F3}\t{Percentile(95):F3}\t{1e9 / Mean:F3}\t{ManagedBytes}\t{processMs:F3}\t\t{Count}");
    }
}
