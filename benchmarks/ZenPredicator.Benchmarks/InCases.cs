using System.Text;
using System.Text.Json;
using SqlKata;
using SqlKata.Compilers;
using static ZenPredicator.Benchmarks.Workload;

namespace ZenPredicator.Benchmarks;

internal static class InCases
{
    private static string HandText(SqlDialect db, int size)
    {
        if (size == 0)
            return db.Kind == SqlDialectKind.PostgreSql ? "FALSE" : "1 = 0";
        if (db.Kind == SqlDialectKind.PostgreSql)
            return "\"Id\" = ANY(@zp0)";
        if (size > db.ParameterLimit)
            return db.Kind == SqlDialectKind.Sqlite
                ? "\"Id\" IN (SELECT value FROM json_each(@zp0))"
                : "[Id] IN (SELECT CAST([value] AS int) FROM OPENJSON(@zp0))";
        var text = new StringBuilder(db.Kind == SqlDialectKind.Sqlite ? "\"Id\" IN (@zp0" : "[Id] IN (@zp0");
        for (int i = 1; i < size; i++)
            text.Append(", @zp").Append(i);
        return text.Append(')').ToString();
    }

    public static IEnumerable<Workload> Build()
    {
        var map = OrderFields.CreateMap();
        (SqlDialect Dialect, Compiler Compiler)[] databases =
        [
            (new SqliteDialect(legacyParameterLimit: true), new SqliteCompiler()),
            (SqlDialect.SqlServer, new SqlServerCompiler()),
            (SqlDialect.PostgreSql, new PostgresCompiler())
        ];
        foreach (var (db, compiler) in databases)
        {
            foreach (int size in new[] { 0, 5, 100, 3000 })
            {
                var inputs = new[] { Enumerable.Range(1, size).ToArray(), Enumerable.Range(2, size).ToArray() };
                var id = $"P09-{db.Kind}-{size}";
                bool array = size > 0 && db.Kind == SqlDialectKind.PostgreSql;
                bool json = size > db.ParameterLimit;
                var expected = HandText(db, size);
                var prepared = inputs.Select(items => Filter.For<Order>().In(OrderFields.Id, items.AsSpan()).ToSql(db, map)).ToArray();
                yield return Create(id, "Hand", tenant => (Text: HandText(db, size), Values: (int[])inputs[tenant - 1].Clone()),
                    (tenant, result) => Data.Ensure(result.Text == expected && result.Values.SequenceEqual(inputs[tenant - 1])));
                yield return Create(id, "ZenPredicator", tenant => Filter.For<Order>().In(OrderFields.Id, inputs[tenant - 1].AsSpan()).ToSql(db, map),
                    (tenant, result) =>
                    {
                        var values = inputs[tenant - 1];
                        Data.Ensure(result.Parameters.Count == (array || json ? 1 : size));
                        if (size == 0)
                            Data.Ensure(result.Text == expected);
                        else if (array)
                            Data.Ensure(result.Text.Contains("ANY(", StringComparison.Ordinal) && ((int[])result.Parameters[0].Value!).SequenceEqual(values));
                        else if (json)
                            Data.Ensure(result.Text.Contains(db.Kind == SqlDialectKind.Sqlite ? "json_each(" : "OPENJSON(", StringComparison.Ordinal)
                                && JsonSerializer.Deserialize<int[]>((string)result.Parameters[0].Value!)!.SequenceEqual(values));
                        else
                            Data.Ensure(Enumerable.Range(0, size).All(i => Equals(result.Parameters[i].Value, values[i])));
                        if (db.Kind == SqlDialectKind.Sqlite)
                            Data.CheckSql(Data.Select + result.WhereClause, result.ToDapperParameters(), Data.Rows.Select(row => row.Id).Intersect(values));
                    });

                if (array || json)
                {
                    void CheckPayload(int tenant, object? value) =>
                        Data.Ensure((value is string s ? JsonSerializer.Deserialize<int[]>(s)! : (IEnumerable<int>)value!).SequenceEqual(inputs[tenant - 1]));
                    yield return Create(id + "-payload", "ZenPredicator", tenant => prepared[tenant - 1].Parameters[0].Value, CheckPayload);
                    yield return Create(id + "-payload", "Hand", tenant =>
                        json ? JsonSerializer.Serialize(inputs[tenant - 1]) : inputs[tenant - 1].Clone(), CheckPayload);

                    var frozen = prepared.Select(result => result.PrepareSets()).ToArray();
                    var owned = inputs.Select(values => (int[])values.Clone()).ToArray();
                    object HandPrepare(int tenant) => json
                        ? JsonSerializer.Serialize(owned[tenant - 1])
                        : new System.Collections.ObjectModel.ReadOnlyCollection<int>(new ArraySegment<int>(owned[tenant - 1]));
                    object[] saved = [HandPrepare(1), HandPrepare(2)];
                    yield return Create(id + "-prepare", "ZenPredicator", tenant => prepared[tenant - 1].PrepareSets(),
                        (tenant, result) => CheckPayload(tenant, result.Parameters[0].Value));
                    yield return Create(id + "-prepare", "Hand", HandPrepare, CheckPayload);
                    yield return Create(id + "-prepared", "ZenPredicator", tenant => frozen[tenant - 1].Parameters[0].Value, CheckPayload);
                    yield return Create(id + "-prepared", "Hand", tenant => saved[tenant - 1], CheckPayload);
                }
                if (db.Kind == SqlDialectKind.SqlServer && size > 2100)
                    continue;
                yield return Create(id, "SqlKata", tenant => compiler.Compile(new Query("Orders")
                    .WhereIn(nameof(Order.Id), inputs[tenant - 1])), (tenant, result) =>
                {
                    var values = inputs[tenant - 1];
                    Data.Ensure(result.Bindings.Cast<int>().SequenceEqual(values));
                    if (db.Kind == SqlDialectKind.Sqlite)
                        Data.CheckSql(result.Sql, result.NamedBindings, Data.Rows.Select(row => row.Id).Intersect(values));
                });
            }
        }
    }
}
