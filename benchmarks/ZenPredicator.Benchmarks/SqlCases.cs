using Dapper;
using Dapper.SimpleSqlBuilder;
using Dommel;
using InterpolatedSql;
using Microsoft.Data.Sqlite;
using SqlKata;
using SqlKata.Compilers;
using Vali_Flow.Core.Builder;
using Vali_Flow.Sql.Extensions;
using static ZenPredicator.Benchmarks.Workload;
using FlowSqlite = Vali_Flow.Sql.Dialects.SqliteDialect;

namespace ZenPredicator.Benchmarks;

internal sealed partial class SqlCases : IDisposable
{
    private const string Pattern = """(Priority <> @status OR Priority IS NULL) AND Note LIKE @pattern ESCAPE '\'""";
    private static readonly InterpolatedSql.SqlBuilders.SqlBuilderFactory Factory = new();
    private readonly SqliteConnection _connection = Data.Open();
    private readonly List<System.Data.Common.DbCommand> _commands = [];
    private readonly SqliteCommand _existing;
    private readonly SqliteCompiler _compiler = new();

    public SqlCases()
    {
        _existing = _connection.CreateCommand();
        _existing.CommandText = Data.Select + Data.Where;
        _reference.Connection = _connection;
        _referenceRebind.Connection = _connection;
        _reference.CommandText = _referenceRebind.CommandText = "SELECT @zp0";
        _rebind.Connection = _connection;
        Add(_existing, 1);
    }

    public void Dispose()
    {
        _reference.Dispose();
        _rebind.Dispose();
        _referenceRebind.Dispose();
        foreach (var command in _commands)
            command.Dispose();
        _existing.Dispose();
        _connection.Dispose();
    }

    internal static Query Query(int tenant) => new Query("Orders").Where(nameof(Order.TenantId), tenant).Where(nameof(Order.Status), Data.Status);
    internal static ValiFlow<Order> Flow(int tenant) => new ValiFlow<Order>().EqualTo(row => row.TenantId, tenant).And().EqualTo(row => row.Status, Data.Status);
    internal static (string Text, DynamicParameters Parameters) DommelWhere(int tenant)
    {
        var text = new SqlExpression<Order>(new SqliteSqlBuilder()).Where(PredicateCases.Pair(tenant)).ToSql(out var parameters);
        return (text, parameters);
    }

    internal static (string Text, object? Parameters) Template(int tenant, string template)
    {
        var sql = new SqlBuilder().Where("TenantId = @tenant AND Status = @status", new { tenant, status = Data.Status })
            .AddTemplate(template);
        return (sql.RawSql, sql.Parameters);
    }

    internal static (string Text, object? Parameters) Simple(int tenant)
    {
        var builder = SimpleBuilder.Create($"SELECT Id FROM Orders WHERE TenantId = {tenant} AND Status = {Data.Status}");
        return (builder.Sql, builder.Parameters);
    }

    internal static IInterpolatedSql Interpolate(int tenant) =>
        Factory.Create($"SELECT Id FROM Orders WHERE TenantId = {tenant} AND Status = {Data.Status}").Build();

    internal static void CheckInterpolated(int tenant, IInterpolatedSql result)
    {
        var parameters = new DynamicParameters();
        for (var i = 0; i < result.SqlParameters.Count; i++)
            parameters.Add("p" + i, result.SqlParameters[i].Argument);
        Data.CheckPair(tenant, result.Sql, parameters);
    }

    private static DynamicParameters Dynamic(int tenant)
    {
        var parameters = new DynamicParameters();
        parameters.Add("tenant", tenant);
        parameters.Add("status", Data.Status);
        return parameters;
    }

    private static void Add(SqliteCommand command, int tenant)
    {
        command.Parameters.AddWithValue("@tenant", tenant);
        command.Parameters.AddWithValue("@status", Data.Status);
    }

    private Workload Bind(string name, Action<SqliteCommand, int> bind, string sql = Data.Select + Data.Where)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        _commands.Add(command);
        return Create("P08", name, tenant =>
        {
            command.Parameters.Clear();
            bind(command, tenant);
            return command;
        }, CheckBound);
    }

    private static void CheckBound(int tenant, SqliteCommand command)
    {
        Data.Ensure(command.Parameters.Count == 2);
        using var reader = command.ExecuteReader();
        var ids = new List<int>();
        while (reader.Read())
            ids.Add(reader.GetInt32(0));
        Data.Ensure(ids.Order().SequenceEqual(Data.Matches(Data.Pair, tenant)));
    }

    internal static string Escape() =>
        "%" + Data.Needle.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal) + "%";

    public IEnumerable<Workload> Build()
    {
        var inputs = new[] { 1, 2 };
        var queries = inputs.Select(Query).ToArray();
        var flows = inputs.Select(Flow).ToArray();
        var expressions = inputs.Select(PredicateCases.Pair).ToArray();
        var builder = new SqliteSqlBuilder();
        var sqlite = new FlowSqlite();

        yield return Create("P06", "Hand", tenant => (Data.Where, tenant, status: Data.Status),
            (tenant, result) => Data.CheckPair(tenant, Data.Select + result.Where, new { result.tenant, result.status }));
        yield return Create("P06", "Dommel", tenant =>
        {
            var text = new SqlExpression<Order>(builder).Where(expressions[tenant - 1]).ToSql(out var parameters);
            return (text, parameters);
        }, (tenant, result) => Data.CheckPair(tenant, Data.Select + result.text, result.parameters));
        yield return Create("P06", "Dapper.SqlBuilder", tenant => Template(tenant, "/**where**/"),
            (tenant, result) => Data.CheckPair(tenant, Data.Select + result.Text, result.Parameters));
        yield return Create("P06", "SqlKata", tenant => _compiler.Compile(queries[tenant - 1]),
            (tenant, result) => Data.CheckPair(tenant, result.Sql, result.NamedBindings));
        yield return Create("P06", "Vali-Flow.Sql", tenant => flows[tenant - 1].ToSql(sqlite),
            (tenant, result) => Data.CheckPair(tenant, Data.Select + "WHERE " + result.Sql, result.Parameters));

        yield return Create("P07", "Hand", tenant => (Text: Data.Select + Data.Where, tenant, status: Data.Status),
            (tenant, result) => Data.CheckPair(tenant, result.Text, new { result.tenant, result.status }));
        yield return Create("P07", "Dapper.SqlBuilder", tenant => Template(tenant, Data.Select + "/**where**/"),
            (tenant, result) => Data.CheckPair(tenant, result.Text, result.Parameters));
        yield return Create("P07", "Dapper.SimpleSqlBuilder", Simple, (tenant, result) => Data.CheckPair(tenant, result.Text, result.Parameters));
        yield return Create("P07", "InterpolatedSql", Interpolate, CheckInterpolated);

        var dynamic = inputs.Select(Dynamic).ToArray();
        var templates = inputs.Select(i => (DynamicParameters)Template(i, "/**where**/").Parameters!).ToArray();
        var results = flows.Select(f => f.ToSql(sqlite)).ToArray();
        yield return Bind("Hand", Add);
        yield return Bind("Dapper", (command, tenant) => dynamic[tenant - 1].AddParameters(command));
        yield return Bind("Dapper.SqlBuilder", (command, tenant) => templates[tenant - 1].AddParameters(command));
        yield return Bind("Vali-Flow.Sql", (command, tenant) => results[tenant - 1].ApplyTo(command),
            Data.Select + "WHERE " + results[0].Sql);
        yield return Create("P08-rebind", "Hand", tenant =>
        {
            _existing.Parameters[0].Value = tenant;
            _existing.Parameters[1].Value = Data.Status;
            return _existing;
        }, CheckBound);

        yield return Create("P10", "Hand", _ => (Text: Pattern, status: Data.Status, pattern: Escape()),
            (_, result) => Data.CheckSql(Data.Select + "WHERE " + result.Text, new { result.status, result.pattern }, Data.Matches(Data.Pattern, 0)));
        yield return Create("P10", "SqlKata", _ => _compiler.Compile(new Query("Orders")
            .Where(q => q.WhereNot(nameof(Order.Priority), Data.Status).OrWhereNull(nameof(Order.Priority)))
            .WhereRaw("""Note LIKE ? ESCAPE '\'""", Escape())),
            (_, result) => Data.CheckSql(result.Sql, result.NamedBindings, Data.Matches(Data.Pattern, 0)));

        yield return Create("P11", "SqlKata", Page, (tenant, query) => CheckPage(tenant, _compiler.Compile(query)));
        yield return Create("P11-sql", "SqlKata", tenant => _compiler.Compile(Page(tenant)), CheckPage);
    }

    private static Query Page(int tenant) => new Query("Orders").Where(nameof(Order.TenantId), tenant)
        .OrderBy(nameof(Order.Id)).Offset(8).Limit(8);

    private static void CheckPage(int tenant, SqlResult result) =>
        Data.CheckSql(result.Sql, result.NamedBindings, Data.Matches(Data.Single, tenant).Skip(8).Take(8), ordered: true);
}
