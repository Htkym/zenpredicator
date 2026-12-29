using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Gridify;
using Linq.PredicateBuilder;
using FlexQuery.NET.Builders.Fluent;
using SqlKata.Compilers;
using Vali_Flow.Sql.Extensions;
using static ZenPredicator.Benchmarks.Workload;
using FlowSqlite = Vali_Flow.Sql.Dialects.SqliteDialect;

namespace ZenPredicator.Benchmarks;

[SimpleJob(RunStrategy.ColdStart, launchCount: 8, warmupCount: 0, iterationCount: 1, invocationCount: 1)]
[MemoryDiagnoser]
public class ColdStartBenchmarks
{
    private Workload _item = null!;

    public static IEnumerable<string> Methods => Cases().Select(item => item.Method);

    [ParamsSource(nameof(Methods))]
    public string Method { get; set; } = "";

    [GlobalSetup]
    public void Setup() => _item = Cases().Single(item => item.Method == Method);

    [Benchmark]
    public void FirstCall() => _item.Execute(1);

    [GlobalCleanup]
    public void Verify() => _item.Check(1);

    internal static IEnumerable<Workload> Cases()
    {
        yield return Create("P13", "ZenPredicator-filter", PredicateCases.FilterPair, (tenant, filter) => PredicateCases.CheckPair(tenant, filter.ToExpression()));
        yield return Create("P13", "ZenPredicator", tenant => PredicateCases.FilterPair(tenant).ToSql(SqlDialect.Sqlite, OrderFields.CreateMap()), SqlCases.CheckResult);
        yield return Create("P13", "ZenPredicator-static", tenant => (
            Text: OrderQueries.ByTenantAndStatus().GetSql(SqlDialectKind.Sqlite),
            Args: new OrderQueries.ByTenantAndStatusParameters((tenant, Data.Status), SqlDialectKind.Sqlite)),
            (tenant, result) => Data.CheckPair(tenant, Data.Select + "WHERE " + result.Text, result.Args));
        yield return Create("P13", "Hand-SQL", tenant => (Text: Data.Select + Data.Where, tenant, status: Data.Status),
            (tenant, result) => Data.CheckPair(tenant, result.Text, new { result.tenant, result.status }));
        yield return Create("P13", "Hand", PredicateCases.Pair, PredicateCases.CheckPair);
        yield return Create("P13", "LinqKit.Core", PredicateCases.Kit, PredicateCases.CheckPair);
        yield return Create("P13", "Linq.PredicateBuilder", tenant => QueryableBuilderExtensions.BuildPredicate<Order>(
            b => b.Equals(row => row.TenantId, tenant).And.Equals(row => row.Status, Data.Status),
            new OperationStrategy(BuilderOptions.Default))!, PredicateCases.CheckPair);
        yield return Create("P13", "LinqBuilder", PredicateCases.Specification,
            (tenant, spec) => PredicateCases.CheckPair(tenant, spec.Internal.QuerySpecification.AsExpression()!));
        yield return Create("P13", "Ardalis.Specification", tenant => new PredicateCases.TenantSpec(tenant, false),
            (tenant, spec) => PredicateCases.CheckPair(tenant, spec.WhereExpressions.Single().Filter));
        yield return Create("P13", "Vali-Flow.Core", SqlCases.Flow, (tenant, flow) => PredicateCases.CheckPair(tenant, flow.Build()));
        yield return Create("P13", "DataFilters", tenant => new DataFilters.MultiFilter
        {
            Logic = DataFilters.FilterLogic.And,
            Filters =
            [
                new DataFilters.Filter(nameof(Order.TenantId), DataFilters.FilterOperator.EqualTo, tenant),
                new DataFilters.Filter(nameof(Order.Status), DataFilters.FilterOperator.EqualTo, Data.Status)
            ]
        }, (tenant, filter) =>
        {
            var terms = filter.Filters.Cast<DataFilters.Filter>().ToArray();
            Data.Ensure(terms.Length == 2 && Equals(terms[0].Value, tenant) && Equals(terms[1].Value, Data.Status));
        });
        yield return Create("P13", "Gridify", tenant => new GridifyQuery { Filter = $"TenantId={tenant},Status={Data.Status}" }.GetFilteringExpression<Order>(),
            PredicateCases.CheckPair);
        yield return Create("P13", "FlexQuery.NET", tenant => new FluentQueryBuilder()
            .Filter(f => f.Equal(nameof(Order.TenantId), tenant).Equal(nameof(Order.Status), Data.Status)).Build(),
            (tenant, query) => Data.Ensure(query.Filter!.Filters!.Count == 2 &&
                query.Filter.Filters[0].Value == tenant.ToString(System.Globalization.CultureInfo.InvariantCulture) && query.Filter.Filters[1].Value == "3"));
        yield return Create("P13", "Dommel", SqlCases.DommelWhere, (tenant, result) => Data.CheckPair(tenant, Data.Select + result.Text, result.Parameters));
        yield return Create("P13", "Dapper.SqlBuilder", tenant => SqlCases.Template(tenant, Data.Select + "/**where**/"),
            (tenant, result) => Data.CheckPair(tenant, result.Text, result.Parameters));
        yield return Create("P13", "SqlKata", tenant => new SqliteCompiler().Compile(SqlCases.Query(tenant)),
            (tenant, result) => Data.CheckPair(tenant, result.Sql, result.NamedBindings));
        yield return Create("P13", "Vali-Flow.Sql", tenant => SqlCases.Flow(tenant).ToSql(new FlowSqlite()),
            (tenant, result) => Data.CheckPair(tenant, Data.Select + "WHERE " + result.Sql, result.Parameters));
        yield return Create("P13", "Dapper.SimpleSqlBuilder", SqlCases.Simple, (tenant, result) => Data.CheckPair(tenant, result.Text, result.Parameters));
        yield return Create("P13", "InterpolatedSql", SqlCases.Interpolate, SqlCases.CheckInterpolated);
    }
}
