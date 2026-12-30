using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.Data.Sqlite;
using static ZenPredicator.Benchmarks.Workload;

namespace ZenPredicator.Benchmarks;

public readonly record struct TextInput(string Note);

public static partial class OrderQueries
{
    [ZenNpgsqlBinding]
    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id))]
    public static partial CompiledQuery<Order, (int TenantId, int Status)> SelectIds();

    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, TextInput> WithNote();

    [ZenPredicate(typeof(Order))]
    [ZenWhere(nameof(Order.Priority), ZenOperator.NotEqual)]
    [ZenWhere(nameof(Order.Note), ZenOperator.Contains)]
    public static partial CompiledPredicate<Order, (int Priority, string Note)> Search();

    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, (int TenantId, int Status)> ByTenantAndStatus();
}

internal sealed partial class SqlCases
{
    private sealed class ReusableCommand : SqliteCommand
    {
        private readonly SqliteParameter _parameter = new();

        protected override DbParameter CreateDbParameter() => _parameter;
    }

    private sealed class IdentityCapture : SqlMapper.IDynamicParameters
    {
        public SqlMapper.Identity Identity { get; private set; } = null!;
        public void AddParameters(IDbCommand command, SqlMapper.Identity identity) => Identity = identity;
    }

    private readonly ReusableCommand _reference = new();
    private readonly SqliteCommand _rebind = new();
    private readonly SqliteCommand _referenceRebind = new();

    public IEnumerable<Workload> All() =>
        PredicateCases.Build().Concat(Build()).Concat(Generated()).Concat(InCases.Build()).Concat(PostgreSqlBindings());

    internal static void CheckResult(int tenant, SqlPredicateResult result) =>
        Data.CheckPair(tenant, Data.Select + result.WhereClause, result.ToDapperParameters());

    private static void CheckStatic(int tenant, string sql)
    {
        var parameters = new OrderQueries.ByTenantAndStatusParameters((tenant, Data.Status), SqlDialectKind.Sqlite);
        Data.CheckPair(tenant, Data.Select + "WHERE " + sql, parameters);
    }

    private IEnumerable<Workload> Generated()
    {
        var map = OrderFields.CreateMap();
        var filters = new[] { PredicateCases.FilterPair(1), PredicateCases.FilterPair(2) };
        var results = filters.Select(filter => filter.ToSql(SqlDialect.Sqlite, map)).ToArray();
        var direct = results.Select(result => result.ToDapperParameters()).ToArray();
        var uncached = new SqlCompileOptions { UseCache = false };
        var capture = new IdentityCapture();
        _connection.ExecuteScalar<int>("SELECT 1", capture);
        _rebind.Parameters.Clear();
        _rebind.CommandText = Data.Select + results[0].WhereClause;
        results[0].ApplyTo(_rebind);

        yield return Create("P05", "ZenPredicator-static",
            tenant => OrderQueries.ByTenantAndStatus().ToExpression((tenant, Data.Status)), PredicateCases.CheckPair);
        yield return Create("P05-spec", "ZenPredicator", tenant => OrderQueries.SelectIds().ToQuerySpec((tenant, Data.Status)),
            (tenant, spec) =>
            {
                Data.Ensure(spec.SelectedFields is [{ PropertyPath: nameof(Order.Id) }]);
                PredicateCases.CheckPair(tenant, spec.Filter.ToExpression());
            });
        yield return Create("P06", "ZenPredicator", tenant => filters[tenant - 1].ToSql(SqlDialect.Sqlite, map), CheckResult);
        yield return Create("P06", "ZenPredicator-new", tenant => filters[tenant - 1].ToSql(SqlDialect.Sqlite, map, uncached), CheckResult);
        yield return Create("P07", "ZenPredicator", tenant => SqlTemplate.Apply(Data.Select + "/*where*/", results[tenant - 1]),
            (tenant, text) => Data.CheckPair(tenant, text, direct[tenant - 1]));
        const string template = Data.Select + "/*where*/";
        var compiled = SqlTemplate.Compile(template);
        void CheckTemplate(int tenant, string text) => Data.CheckPair(tenant, text, direct[tenant - 1]);
        yield return Create("P07-compile", "ZenPredicator", _ => SqlTemplate.Compile(template),
            (tenant, plan) => CheckTemplate(tenant, plan.Apply(results[tenant - 1])));
        yield return Create("P07-first", "ZenPredicator",
            tenant => SqlTemplate.Compile(template).Apply(results[tenant - 1]), CheckTemplate);
        yield return Create("P07-compiled", "ZenPredicator",
            tenant => compiled.Apply(results[tenant - 1]), CheckTemplate);
        var layouts = Enumerable.Range(0, 64).Select(i => filters[i & 1].ToSql(SqlDialect.Sqlite, map,
            new SqlCompileOptions { ParameterPrefix = $"@layout{i}_", UseCache = false })).ToArray();
        int cursor = -1;
        yield return Create("P07-rotation", "ZenPredicator", _ => compiled.Apply(layouts[cursor = (cursor + 1) & 63]),
            (_, text) => Data.CheckPair(1 + (cursor & 1), text, layouts[cursor].ToDapperParameters()));
        static void CheckFixed(int tenant, string sql) =>
            Data.CheckPair(tenant, sql, new OrderQueries.SelectIdsParameters((tenant, Data.Status), SqlDialectKind.Sqlite));
        yield return Create("P07-fixed", "ZenPredicator", _ => OrderQueries.SelectIds().GetSql(SqlDialectKind.Sqlite), CheckFixed);
        yield return Create("P07-fixed", "Hand", _ => """SELECT "Id" FROM "Orders" WHERE "TenantId" = @zp0 AND "Status" = @zp1""", CheckFixed);
        yield return Bind("ZenPredicator", (command, tenant) => direct[tenant - 1].AddParameters(command, capture.Identity),
            _rebind.CommandText);
        yield return Bind("ZenPredicator-static", (command, tenant) =>
            new OrderQueries.ByTenantAndStatusParameters((tenant, Data.Status), SqlDialectKind.Sqlite).AddParameters(command, capture.Identity),
            Data.Select + "WHERE " + OrderQueries.ByTenantAndStatus().GetSql(SqlDialectKind.Sqlite));
        yield return Create("P08-rebind", "ZenPredicator", tenant =>
        {
            results[tenant - 1].Rebind(_rebind);
            return _rebind;
        }, CheckBound);

        var texts = new[] { "first", "second" };
        var reference = texts.Select(t => Filter.For<Order>().Equal(OrderFields.Note, t).ToSql(SqlDialect.Sqlite, map)).ToArray();
        _referenceRebind.Parameters.Clear();
        reference[0].ApplyTo(_referenceRebind);
        void CheckText(int tenant, SqliteCommand command) => Data.Ensure(command.Parameters.Count == 1 &&
            command.Parameters[0].ParameterName == "@zp0" && Equals(command.ExecuteScalar(), texts[tenant - 1]));

        yield return Create("P08-ref", "Hand", tenant =>
        {
            _reference.Parameters.Clear();
            var parameter = ((IDbCommand)_reference).CreateParameter();
            parameter.ParameterName = "@zp0";
            parameter.Value = texts[tenant - 1];
            _reference.Parameters.Add(parameter);
            return _reference;
        }, CheckText);
        yield return Create("P08-ref", "ZenPredicator", tenant =>
        {
            _reference.Parameters.Clear();
            reference[tenant - 1].ApplyTo(_reference);
            return _reference;
        }, CheckText);
        yield return Create("P08-ref-rebind", "Hand", tenant =>
        {
            _referenceRebind.Parameters["@zp0"].Value = texts[tenant - 1];
            return _referenceRebind;
        }, CheckText);
        yield return Create("P08-ref-rebind", "ZenPredicator", tenant =>
        {
            reference[tenant - 1].Rebind(_referenceRebind);
            return _referenceRebind;
        }, CheckText);

        var setup = _connection.CreateCommand();
        _commands.Add(setup);
        yield return Create("P08-setup", "Hand", tenant =>
        {
            setup.Parameters.Clear();
            setup.CommandText = """SELECT "Id" FROM "Orders" WHERE "TenantId" = @zp0 AND "Status" = @zp1""";
            setup.Parameters.AddWithValue("@zp0", tenant);
            setup.Parameters.AddWithValue("@zp1", Data.Status);
            return setup;
        }, CheckBound);
        yield return Create("P08-setup", "ZenPredicator", tenant =>
        {
            setup.Parameters.Clear();
            var initial = OrderQueries.SelectIds().Prepare(setup, SqlDialectKind.Sqlite);
            initial.Bind((tenant, Data.Status));
            return setup;
        }, CheckBound);

        var prepared = _connection.CreateCommand();
        _commands.Add(prepared);
        var binding = OrderQueries.SelectIds().Prepare(prepared, SqlDialectKind.Sqlite);
        var tenantParameter = prepared.Parameters[0];
        var statusParameter = prepared.Parameters[1];
        yield return Create("P08-prepared", "Hand", tenant =>
        {
            tenantParameter.Value = tenant;
            statusParameter.Value = Data.Status;
            return prepared;
        }, CheckBound);
        yield return Create("P08-prepared", "ZenPredicator", tenant =>
        {
            binding.Bind((tenant, Data.Status));
            return prepared;
        }, CheckBound);
        static void CheckBoth(int tenant, SqliteCommand command)
        {
            using var reader = command.ExecuteReader();
            var ids = new List<int>();
            while (reader.Read()) ids.Add(reader.GetInt32(0));
            Data.Ensure(ids.Order().SequenceEqual(Data.Matches(static (row, t) => row.TenantId == t && row.Status == t + 1, tenant)));
        }
        yield return Create("P08-prepared-both", "Hand", tenant =>
        {
            tenantParameter.Value = tenant;
            statusParameter.Value = tenant + 1;
            return prepared;
        }, CheckBoth);
        yield return Create("P08-prepared-both", "ZenPredicator", tenant =>
        {
            binding.Bind((tenant, tenant + 1));
            return prepared;
        }, CheckBoth);
        int sequence = 0;
        void CheckDistinct(int _, SqliteCommand command)
        {
            Data.Ensure(Equals(command.Parameters[0].Value, sequence) && Equals(command.Parameters[1].Value, -sequence));
        }
        yield return Create("P08-prepared-distinct", "Hand", _ =>
        {
            sequence = (sequence + 1) & 65535;
            tenantParameter.Value = sequence;
            statusParameter.Value = -sequence;
            return prepared;
        }, CheckDistinct);
        yield return Create("P08-prepared-distinct", "ZenPredicator", _ =>
        {
            sequence = (sequence + 1) & 65535;
            binding.Bind((sequence, -sequence));
            return prepared;
        }, CheckDistinct);
        var textCommand = _connection.CreateCommand();
        _commands.Add(textCommand);
        textCommand.CommandText = "SELECT @zp0";
        var textBinding = OrderQueries.WithNote().Prepare(textCommand, SqlDialectKind.Sqlite);
        var textParameter = textCommand.Parameters[0];
        yield return Create("P08-prepared-text", "Hand", tenant =>
        {
            textParameter.Value = texts[tenant - 1];
            return textCommand;
        }, CheckText);
        yield return Create("P08-prepared-text", "ZenPredicator", tenant =>
        {
            textBinding.Bind(new(texts[tenant - 1]));
            return textCommand;
        }, CheckText);

        yield return Create("P10", "ZenPredicator-static", _ =>
            (Text: OrderQueries.Search().GetSql(SqlDialectKind.Sqlite),
                Args: new OrderQueries.SearchParameters((Data.Status, Data.Needle), SqlDialectKind.Sqlite)),
            (_, result) => Data.CheckSql(Data.Select + "WHERE " + result.Text, result.Args, Data.Matches(Data.Pattern, 0)));
        yield return Create("P10", "ZenPredicator", _ =>
        {
            var result = Filter.For<Order>().NotEqual(OrderFields.Priority, (int?)Data.Status)
                .Contains(OrderFields.Note, Data.Needle).ToSql(SqlDialect.Sqlite, map);
            return (result.Text, status: result.Parameters[0].Value, pattern: result.Parameters[1].Value);
        }, (_, result) => Data.CheckSql(Data.Select + "WHERE " + result.Text,
            new { zp0 = result.status, zp1 = result.pattern }, Data.Matches(Data.Pattern, 0)));

        var table = new EntityMapBuilder<Order>().Table("Orders")
            .Column(OrderFields.Id, nameof(Order.Id)).Column(OrderFields.TenantId, nameof(Order.TenantId)).Build();
        static QuerySpec<Order> Page(int tenant) => new QuerySpec<Order>(Filter.For<Order>().Equal(OrderFields.TenantId, tenant))
            .OrderByField(OrderFields.Id).Page(8, 8);
        static void CheckPage(int tenant, SqlPredicateResult result) =>
            Data.CheckSql(result.Text, result.ToDapperParameters(), Data.Matches(Data.Single, tenant).Skip(8).Take(8), ordered: true);
        yield return Create("P11", "ZenPredicator", Page, (tenant, page) => CheckPage(tenant, page.ToSql(SqlDialect.Sqlite, table)));
        yield return Create("P11-sql", "ZenPredicator", tenant => Page(tenant).ToSql(SqlDialect.Sqlite, table), CheckPage);

        yield return Create("P12", "ZenPredicator-generated", tenant => PredicateCases.FilterPair(tenant).ToSql(SqlDialect.Sqlite, map), CheckResult);
        yield return Create("P12", "ZenPredicator-lambda", tenant => Filter.For<Order>()
            .Equal(row => row.TenantId, tenant).Equal(row => row.Status, Data.Status).ToSql(SqlDialect.Sqlite, map), CheckResult);
        yield return Create("P12", "Hand", tenant => (Text: Data.Where, tenant, status: Data.Status),
            (tenant, result) => Data.CheckPair(tenant, Data.Select + result.Text, new { result.tenant, result.status }));
        yield return Create("P12-static", "ZenPredicator", _ => OrderQueries.ByTenantAndStatus().GetSql(SqlDialectKind.Sqlite), CheckStatic);
        yield return Create("P12-static", "Hand", _ => "TenantId = @zp0 AND Status = @zp1", CheckStatic);
    }
}
