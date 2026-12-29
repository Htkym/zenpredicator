using Ardalis.Specification;
using FlexQuery.NET.Builders.Fluent;
using FlexQuery.NET.Models;
using Gridify;
using Gridify.Syntax;
using Linq.PredicateBuilder;
using LinqBuilder;
using LinqBuilder.OrderBy;
using LinqKit;
using Vali_Flow.Core.Builder;
using static ZenPredicator.Benchmarks.Workload;
using Predicate = System.Linq.Expressions.Expression<System.Func<ZenPredicator.Benchmarks.Order, bool>>;
using Spec = LinqBuilder.ISpecification<ZenPredicator.Benchmarks.Order>;

namespace ZenPredicator.Benchmarks;

internal static class PredicateCases
{
    private sealed record Search(int? TenantId, int? Id = null, int? MinimumId = null, int? MaximumId = null,
        int? MinAmount = null, int? MaxAmount = null, int? Amount = null, int? Priority = null, int? Excluded = null,
        int? Status = Data.Status);

    private static readonly Search[] Inputs = [new(1), new(2)];

    internal sealed class TenantSpec : Ardalis.Specification.Specification<Order>
    {
        public TenantSpec(int tenant, bool paged)
        {
            if (paged)
                Query.Where(row => row.TenantId == tenant).OrderBy(row => row.Id).Skip(8).Take(8);
            else
                Query.Where(row => row.TenantId == tenant && row.Status == Data.Status);
        }
    }

    internal static Predicate Single(int tenant) => row => row.TenantId == tenant;
    internal static Predicate Pair(int tenant) => row => row.TenantId == tenant && row.Status == Data.Status;
    internal static Predicate Kit(int tenant) => PredicateBuilder.And(Single(tenant), row => row.Status == Data.Status);
    internal static Predicate Builder(int tenant) =>
        QueryableBuilderExtensions.BuildPredicate<Order>(b => b.Equals(row => row.TenantId, tenant), new OperationStrategy(BuilderOptions.Default))!;

    internal static Spec Specification(int tenant) =>
        Spec<Order>.New(row => row.TenantId == tenant).And(Spec<Order>.New(row => row.Status == Data.Status));

    internal static QueryOptions Flex(int tenant) =>
        new FluentQueryBuilder().Filter(f => f.Equal(nameof(Order.TenantId), tenant))
            .Sort(s => s.Ascending(nameof(Order.Id))).Page(2, 8).Build();

    internal static void CheckFlex(int tenant, QueryOptions result)
    {
        var filter = result.Filter!.Filters!.Single();
        Data.Ensure(filter.Field == nameof(Order.TenantId) && filter.Value == tenant.ToString(System.Globalization.CultureInfo.InvariantCulture)
            && result.Sort!.Single() is { Field: nameof(Order.Id), Descending: false }
            && result.Paging is { Page: 2, PageSize: 8 });
    }

    public static IEnumerable<Workload> Build()
    {
        yield return Create("P01", "ZenPredicator", tenant => Filter.For<Order>().Equal(OrderFields.TenantId, tenant),
            (tenant, filter) => CheckSingle(tenant, filter.ToExpression()));
        yield return Create("P02", "ZenPredicator", tenant => Filter.For<Order>().Equal(OrderFields.TenantId, tenant)
            .AndGroup(group => group.Equal(OrderFields.Status, 1).OrEqual(OrderFields.Status, 3))
            .GreaterThanOrEqual(OrderFields.Amount, 20).LessThan(OrderFields.Amount, 80),
            (tenant, filter) => CheckNested(tenant, filter.ToExpression()));
        yield return Create("P03", "ZenPredicator", tenant => OptionalFilter(Inputs[tenant - 1]),
            (tenant, filter) => CheckPair(tenant, filter.ToExpression()));
        yield return Create("P04", "ZenPredicator", FilterPair, (tenant, filter) => CheckPair(tenant, filter.ToExpression()));
        var filters = new[] { FilterPair(1), FilterPair(2) };
        var fresh = new ExpressionCompileOptions { UseCache = false };
        yield return Create("P05", "ZenPredicator", tenant => filters[tenant - 1].ToExpression(), CheckPair);
        yield return Create("P05-input", "Hand", Pair, CheckPair);
        yield return Create("P05-input", "ZenPredicator", tenant => FilterPair(tenant).ToExpression(), CheckPair);
        yield return Create("P05", "ZenPredicator-new", tenant => filters[tenant - 1].ToExpression(fresh), CheckPair);

        yield return Create("P01", "Hand", Single, CheckSingle);
        yield return Create("P01", "LinqKit.Core", tenant => PredicateBuilder.New<Order>(row => row.TenantId == tenant),
            (tenant, starter) => CheckSingle(tenant, starter!));
        yield return Create("P01", "Linq.PredicateBuilder", Builder, CheckSingle);
        yield return Create("P01", "Vali-Flow.Core", tenant => new ValiFlow<Order>().EqualTo(row => row.TenantId, tenant),
            (tenant, flow) => CheckSingle(tenant, flow.Build()));
        yield return Create("P01", "DataFilters", tenant => new DataFilters.Filter(nameof(Order.TenantId), DataFilters.FilterOperator.EqualTo, tenant),
            (tenant, filter) => Data.Ensure(filter.Field == nameof(Order.TenantId) && Equals(filter.Value, tenant) && filter.Operator == DataFilters.FilterOperator.EqualTo));

        yield return Create<Predicate>("P02", "Hand", tenant => row => row.TenantId == tenant
            && (row.Status == 1 || row.Status == 3) && row.Amount >= 20 && row.Amount < 80, CheckNested);
        yield return Create("P02", "LinqKit.Core", tenant =>
        {
            Predicate status = row => row.Status == 1;
            var grouped = PredicateBuilder.And(Single(tenant), PredicateBuilder.Or(status, row => row.Status == 3));
            return PredicateBuilder.And(PredicateBuilder.And(grouped, row => row.Amount >= 20), row => row.Amount < 80);
        }, CheckNested);
        yield return Create("P02", "LinqBuilder", tenant => Spec<Order>.New(row => row.TenantId == tenant)
            .And(Spec<Order>.New(row => row.Status == 1).Or(Spec<Order>.New(row => row.Status == 3)))
            .And(Spec<Order>.New(row => row.Amount >= 20)).And(Spec<Order>.New(row => row.Amount < 80)),
            (tenant, spec) => CheckNested(tenant, spec.Internal.QuerySpecification.AsExpression()!));
        yield return Create("P02", "Vali-Flow.Core", tenant => new ValiFlow<Order>().EqualTo(row => row.TenantId, tenant)
            .And().AddSubGroup(b => b.Add(row => row.Status == 1).Or().Add(row => row.Status == 3))
            .And().GreaterThanOrEqualTo(row => row.Amount, 20).And().LessThan(row => row.Amount, 80),
            (tenant, flow) => CheckNested(tenant, flow.Build()));

        yield return Create("P03", "Linq.PredicateBuilder", tenant => OptionalBuilder(Inputs[tenant - 1]), CheckPair);
        yield return Create("P03", "Vali-Flow.Core", tenant => OptionalFlow(Inputs[tenant - 1]),
            (tenant, flow) => CheckPair(tenant, flow.Build()));
        yield return Create("P03", "LinqKit.Core", tenant => OptionalKit(Inputs[tenant - 1]), CheckPair);

        yield return Create("P04", "Hand", Pair, CheckPair);
        yield return Create("P04", "LinqKit.Core", Kit, CheckPair);
        yield return Create("P04", "LinqBuilder", Specification, (tenant, spec) => CheckPair(tenant, spec.Internal.QuerySpecification.AsExpression()!));
        yield return Create("P04", "Ardalis.Specification", tenant => new TenantSpec(tenant, false),
            (tenant, spec) => CheckPair(tenant, spec.WhereExpressions.Single().Filter));

        var mapper = new GridifyMapper<Order>().GenerateMappings();
        var text = new[] { "TenantId=1,Status=3", "TenantId=2,Status=3" };
        var trees = text.Select(filter => SyntaxTree.Parse(filter)).ToArray();
        yield return Create("P05", "Hand", Pair, CheckPair);
        yield return Create("P05", "LinqKit.Core", Kit, CheckPair);
        yield return Create("P05", "LinqBuilder", tenant => Specification(tenant).Internal.QuerySpecification.AsExpression()!, CheckPair);
        yield return Create("P05", "Gridify", tenant => GridifyExtensions.CreateQuery(trees[tenant - 1], mapper), CheckPair);
        yield return Create("P05-parse", "Gridify", tenant => SyntaxTree.Parse(text[tenant - 1]),
            (tenant, tree) => CheckPair(tenant, GridifyExtensions.CreateQuery(tree, mapper)));

        yield return Create("P11", "LinqBuilder", tenant => Spec<Order>.New(Single(tenant))
            .OrderBy(OrderSpec<Order, int>.New(row => row.Id)).Paginate(2, 8), (tenant, spec) =>
            {
                CheckSingle(tenant, spec.Internal.QuerySpecification.AsExpression()!);
                Data.Ensure(spec.Internal is { Skip: 8, Take: 8, OrderSpecifications.Count: 1 });
            });
        yield return Create("P11", "Ardalis.Specification", tenant => new TenantSpec(tenant, true), (tenant, spec) =>
        {
            CheckSingle(tenant, spec.WhereExpressions.Single().Filter);
            Data.Ensure(spec is { Skip: 8, Take: 8 } && spec.OrderExpressions.Count() == 1);
        });
        yield return Create("P11", "FlexQuery.NET", Flex, CheckFlex);
    }

    internal static void CheckSingle(int tenant, Predicate expression) => Data.Check(tenant, expression, Data.Single);
    internal static void CheckPair(int tenant, Predicate expression) => Data.Check(tenant, expression, Data.Pair);
    internal static void CheckNested(int tenant, Predicate expression) => Data.Check(tenant, expression, Data.Nested);

    internal static Filter<Order> FilterPair(int tenant) => Filter.For<Order>().Equal(OrderFields.TenantId, tenant)
        .Equal(OrderFields.Status, Data.Status);

    private static Filter<Order> OptionalFilter(Search input) => Filter.For<Order>()
        .EqualIfSpecified(OrderFields.TenantId, input.TenantId)
        .EqualIfSpecified(OrderFields.Id, input.Id)
        .GreaterThanOrEqualIfSpecified(OrderFields.Id, input.MinimumId)
        .LessThanOrEqualIfSpecified(OrderFields.Id, input.MaximumId)
        .GreaterThanOrEqualIfSpecified(OrderFields.Amount, input.MinAmount)
        .LessThanOrEqualIfSpecified(OrderFields.Amount, input.MaxAmount)
        .EqualIfSpecified(OrderFields.Amount, input.Amount)
        .EqualIfSpecified(OrderFields.Priority, input.Priority)
        .NotEqualIfSpecified(OrderFields.Status, input.Excluded)
        .EqualIfSpecified(OrderFields.Status, input.Status);

    private static Predicate OptionalBuilder(Search input) =>
        QueryableBuilderExtensions.BuildPredicate<Order>(b => b.Equals(row => row.TenantId, input.TenantId)
            .And.Equals(row => row.Id, input.Id)
            .And.Conditional(input.MinimumId.HasValue).Where(row => row.Id >= input.MinimumId)
            .And.Conditional(input.MaximumId.HasValue).Where(row => row.Id <= input.MaximumId)
            .And.Conditional(input.MinAmount.HasValue).Where(row => row.Amount >= input.MinAmount)
            .And.Conditional(input.MaxAmount.HasValue).Where(row => row.Amount <= input.MaxAmount)
            .And.Equals(row => row.Amount, input.Amount)
            .And.Equals(row => row.Priority, input.Priority)
            .And.Conditional(input.Excluded.HasValue).Where(row => row.Status != input.Excluded)
            .And.Equals(row => row.Status, input.Status), new OperationStrategy(BuilderOptions.Default))!;

    private static ValiFlow<Order> OptionalFlow(Search input)
    {
        var flow = new ValiFlow<Order>();
        if (input.TenantId is int tenant) flow.EqualTo(row => row.TenantId, tenant);
        if (input.Id is int id) flow.EqualTo(row => row.Id, id);
        if (input.MinimumId is int first) flow.GreaterThanOrEqualTo(row => row.Id, first);
        if (input.MaximumId is int last) flow.LessThanOrEqualTo(row => row.Id, last);
        if (input.MinAmount is int min) flow.GreaterThanOrEqualTo(row => row.Amount, min);
        if (input.MaxAmount is int max) flow.LessThanOrEqualTo(row => row.Amount, max);
        if (input.Amount is int amount) flow.EqualTo(row => row.Amount, amount);
        if (input.Priority is int priority) flow.Add(row => row.Priority == priority);
        if (input.Excluded is int excluded) flow.NotEqualTo(row => row.Status, excluded);
        if (input.Status is int status) flow.EqualTo(row => row.Status, status);
        return flow;
    }

    private static Predicate OptionalKit(Search input)
    {
        var kit = PredicateBuilder.New<Order>();
        if (input.TenantId is int tenant) kit.And(row => row.TenantId == tenant);
        if (input.Id is int id) kit.And(row => row.Id == id);
        if (input.MinimumId is int first) kit.And(row => row.Id >= first);
        if (input.MaximumId is int last) kit.And(row => row.Id <= last);
        if (input.MinAmount is int min) kit.And(row => row.Amount >= min);
        if (input.MaxAmount is int max) kit.And(row => row.Amount <= max);
        if (input.Amount is int amount) kit.And(row => row.Amount == amount);
        if (input.Priority is int priority) kit.And(row => row.Priority == priority);
        if (input.Excluded is int excluded) kit.And(row => row.Status != excluded);
        if (input.Status is int status) kit.And(row => row.Status == status);
        return kit!;
    }
}
