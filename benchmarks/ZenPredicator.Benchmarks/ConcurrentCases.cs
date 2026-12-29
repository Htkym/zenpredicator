using System.Diagnostics;
using SqlKata;
using SqlKata.Compilers;

namespace ZenPredicator.Benchmarks;

internal static class ConcurrentCases
{
    private const int Workers = 4;
    private const int Shapes = 4096;
    private static readonly string[] Aliases = Enumerable.Range(0, Shapes).Select(i => $"t{i}").ToArray();
    private static readonly string[] Columns = Aliases.Select(alias => $"\"{alias}\".\"TenantId\"").ToArray();

    private delegate (string Text, object? Value) Compile(int index, int tenant);

    public static int Run(bool measure)
    {
        var map = OrderFields.CreateMap();
        var options = Aliases.Select(alias => new SqlCompileOptions { TableAlias = alias }).ToArray();
        var compiler = new SqliteCompiler();
        (string Name, Compile Method)[] methods =
        [
            ("Hand", (index, tenant) => ($"\"{Aliases[index]}\".\"TenantId\" = @zp0", tenant)),
            ("ZenPredicator", (index, tenant) =>
            {
                var sql = Filter.For<Order>().Equal(OrderFields.TenantId, tenant).ToSql(SqlDialect.Sqlite, map, options[index]);
                return (sql.Text, sql.Parameters[0].Value);
            }),
            ("SqlKata", (index, tenant) =>
            {
                var alias = Aliases[index];
                var sql = compiler.Compile(new Query("Orders as " + alias).Where(alias + ".TenantId", tenant));
                return (sql.Sql, sql.Bindings[0]);
            })
        ];
        foreach (var method in methods)
            RunBatch(method.Method, measure ? Shapes : 64);
        if (measure)
        {
            Program.Interleave(methods.Length, (index, round, position) =>
            {
                var (name, method) = methods[index];
                var sample = RunBatch(method, Shapes);
                sample.Print("P14", name, round, position);
            });
        }
        return methods.Length;
    }

    private static Sample RunBatch(Compile compile, int count)
    {
        using var ready = new CountdownEvent(Workers);
        using var start = new ManualResetEventSlim();
        var bytes = new long[Workers];
        var errors = new Exception?[Workers];
        var latency = new long[Workers * count];
        var threads = new Thread[Workers];
        for (int i = 0; i < Workers; i++)
        {
            int worker = i;
            threads[i] = new Thread(() =>
            {
                ready.Signal();
                start.Wait();
                long before = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    for (int j = 0; j < count; j++)
                    {
                        int sequence = j + worker * 1009;
                        int index = (sequence & 3) == 0 ? (sequence >> 2) & 7 : (sequence * 4051) & (Shapes - 1);
                        int tenant = (worker + 1) * count + j;
                        long tick = Stopwatch.GetTimestamp();
                        var result = compile(index, tenant);
                        latency[worker * count + j] = Stopwatch.GetTimestamp() - tick;
                        if (!result.Text.Contains(Columns[index], StringComparison.Ordinal) ||
                            result.Value is not int actual || actual != tenant)
                            throw new InvalidOperationException($"Mixed alias or tenant for {index}/{tenant}.");
                    }
                    bytes[worker] = GC.GetAllocatedBytesForCurrentThread() - before;
                }
                catch (Exception e)
                {
                    errors[worker] = e;
                }
            });
            threads[i].Start();
        }
        ready.Wait();
        long begin = Stopwatch.GetTimestamp();
        start.Set();
        foreach (var thread in threads)
            thread.Join();
        var elapsed = Stopwatch.GetElapsedTime(begin);
        if (errors.Any(e => e is not null))
            throw new AggregateException(errors.OfType<Exception>());
        Data.Ensure(SqlCompiler.CachedShapeCount() <= 2048);
        return new Sample(latency.Length, elapsed.TotalNanoseconds, bytes.Sum(), latency, GC.GetTotalMemory(false));
    }
}
