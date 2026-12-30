using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;

namespace ZenPredicator.Benchmarks;

internal static class Program
{
    internal const int Rounds = 8;
    internal static TextWriter Results { get; } = Console.Out;

    private static async Task<int> Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["--cold-child", var name])
        {
            var item = ColdStartBenchmarks.Cases().Single(w => w.Method == name);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            item.Execute(1);
            var elapsed = Stopwatch.GetElapsedTime(start);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"{elapsed.TotalNanoseconds:R}\t{allocated}");
            item.Check(1);
            return 0;
        }
        var assembly = typeof(Program).Assembly;
        foreach (var dependency in assembly.GetReferencedAssemblies().Select(Assembly.Load).Prepend(assembly))
        {
            if (dependency.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true)
                continue;
            if (dependency != typeof(Linq.PredicateBuilder.BuilderOptions).Assembly)
                throw new InvalidOperationException($"Enable JIT optimization for {dependency.GetName().Name}.");
            Console.Error.WriteLine("Linq.PredicateBuilder 1.1.0 ships with JIT optimization disabled.");
        }
        if (args is ["--allocations"])
        {
            using var suite = new SqlCases();
            var hot = suite.All().Where(w => w.Method == "ZenPredicator" && (w.Id is "P06" or "P07-fixed" or "P07-compiled"
                or "P08-ref" or "P08-ref-rebind" or "P08-prepared" or "P08-prepared-both" or "P08-prepared-text" or "P08-pg-typed" or "P12-static"
                || w.Id.StartsWith("P09-", StringComparison.Ordinal) && w.Id.EndsWith("-prepared", StringComparison.Ordinal))).ToArray();
            Data.Ensure(hot.Length == 15);
            var control = suite.All().Single(w => w.Id == "P05" && w.Method == "ZenPredicator-static");
            control.Measure(4096);
            Data.Ensure(control.Measure(4096).TotalBytes > 0);
            foreach (var item in hot)
            {
                item.Validate();
                item.Measure(4096);
                var sample = item.Measure(4096);
                Console.WriteLine($"{item.Key}\t{sample.Bytes:F4} B/op");
                Data.Ensure(sample.TotalBytes == 0);
            }
            return 0;
        }
        if (args is not ["--paired" or "--validate-only", ..])
        {
            var config = DefaultConfig.Instance.WithOptions(ConfigOptions.DisableOptimizationsValidator);
            var summaries = BenchmarkSwitcher.FromAssembly(assembly).Run(args, config).ToArray();
            return summaries.Any(s => s.HasCriticalValidationErrors || s.Reports.Any(r => !r.Success)) ? 1 : 0;
        }

        var withContainers = args.Contains("--with-containers");
        string? prefix = args.Skip(1).Where(arg => arg != "--with-containers").SingleOrDefault();
        bool Selected(string id) => prefix is null || id.StartsWith(prefix, StringComparison.Ordinal);
        bool measure = args[0] == "--paired";
        Console.Error.WriteLine($"{DateTimeOffset.UtcNow:O} {RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture} logicalCpu={Environment.ProcessorCount} serverGC={GCSettings.IsServerGC} rounds={Rounds} latency={GCSettings.LatencyMode} warmup=500ms");
        if (measure)
            Results.WriteLine("Case\tMethod\tPair\tPosition\tMeanNs\tBytesPerOp\tP50Ns\tP95Ns\tOpsPerSec\tManagedBytes\tProcessMs\tBinaryBytes\tOperations");
        Console.SetOut(Console.Error);

        int visited = 0;
        using var sql = new SqlCases();
        foreach (var group in sql.All().Where(w => Selected(w.Id)).GroupBy(w => w.Id).OrderBy(g => g.Key, StringComparer.Ordinal))
            visited += CheckAndRun(group.ToArray(), measure);
        if (Selected("P13"))
        {
            var cold = ColdStartBenchmarks.Cases().ToArray();
            foreach (var item in cold)
                item.Validate();
            if (measure)
                Interleave(cold.Length, (index, round, position) => RunChild(cold[index], round, position));
            visited += cold.Length;
        }
        if (Selected("P14"))
            visited += ConcurrentCases.Run(measure);
        if (Selected("P15"))
            visited += await DatabaseCases.RunAsync(withContainers, measure).ConfigureAwait(false);

        if (Selected("P16-generator"))
            visited += GeneratorCases.Run(measure);

        if (visited == 0)
            throw new ArgumentException($"No cases matched '{prefix}'.", nameof(args));
        Console.Error.WriteLine($"Validated {visited} cases.");
        return 0;
    }

    internal static int CheckAndRun(Workload[] group, bool measure, bool database = false)
    {
        foreach (var item in group)
            item.Validate();
        if (measure)
        {
            var counts = group.Select(item => item.Calibrate()).ToArray();
            Interleave(group.Length, (index, round, position) =>
            {
                var item = group[index];
                var sample = item.Measure(database ? 128 : counts[index], database);
                sample.Print(item.Id, item.Method, round, position);
            });
        }
        return group.Length;
    }

    internal static void Interleave(int length, Action<int, int, int> run)
    {
        for (int round = 1; round <= Rounds; round++)
        {
            for (int position = 1; position <= length; position++)
            {
                int index = round % 2 == 1 ? position - 1 : length - position;
                run(index, round, position);
            }
        }
    }

    private static void RunChild(Workload item, int round, int position)
    {
        var launch = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Assembly.GetExecutingAssembly().Location, "--cold-child", item.Method },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        long start = Stopwatch.GetTimestamp();
        using var child = Process.Start(launch) ?? throw new InvalidOperationException("Unable to start cold benchmark.");
        var line = child.StandardOutput.ReadLine();
        var startup = Stopwatch.GetElapsedTime(start);
        child.WaitForExit();
        if (child.ExitCode != 0 || line?.Split('\t') is not [var elapsed, var allocated])
            throw new InvalidOperationException($"Cold benchmark {item.Key} failed. {line}");
        var sample = new Sample(1, double.Parse(elapsed, CultureInfo.InvariantCulture), long.Parse(allocated, CultureInfo.InvariantCulture));
        sample.Print(item.Id, item.Method, round, position, startup.TotalMilliseconds);
    }
}
