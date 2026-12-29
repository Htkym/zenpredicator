using Dapper;
using Microsoft.Data.Sqlite;
using Zendiator;
using ZenPredicator;
using ZenValidation;

namespace ZenEcosystemCqrs;

[ZenEntity]
public sealed record Order(int Id, int TenantId, int Total);

public sealed class TenantOrders(int tenantId) : ISpecification<Order>
{
    private readonly Filter<Order> tenant = Filter.For<Order>().Equal(OrderFields.TenantId, tenantId);
    public Filter<Order> ToFilter() => tenant;
}

public sealed record SearchOrders(int Minimum, int Maximum, int PageSize, string SortBy) : IRequest<SearchResult>;
public sealed record SearchResult(IReadOnlyList<int> Ids, string? InvalidField = null);

[ZenValidator]
public sealed partial class SearchValidator : Validator<SearchOrders>
{
    protected override void DefineRules(RuleBuilder<SearchOrders> rules)
    {
        rules.For(x => x.Minimum).GreaterThanOrEqualTo(0);
        rules.For(x => x.Maximum).GreaterThanOrEqualTo(x => x.Minimum);
        rules.For(x => x.PageSize).InclusiveBetween(1, 100);
        rules.For(x => x.SortBy).Must(static key => key is "id" or "total");
    }
}

[Handler]
public sealed class SearchHandler(SqliteConnection connection, ISpecification<Order> tenant)
    : IRequestHandler<SearchOrders, SearchResult>
{
    private static readonly EntityMap<Order> Map = new EntityMapBuilder<Order>().Table("Orders").Build();

    public async ValueTask<SearchResult> HandleAsync(SearchOrders request, CancellationToken cancellationToken)
    {
        var validation = SearchValidator.ValidateFirst(request);
        if (!validation.IsValid)
        {
            return new SearchResult([], validation[0].PropertyPath);
        }

        var range = Filter.For<Order>().Between(OrderFields.Total, request.Minimum, request.Maximum);
        var scoped = ScopedFilter<Order>.Create(tenant.ToFilter(), range);
        var query = new QuerySpec<Order>(scoped);
        if (request.SortBy == "total")
        {
            query = query.OrderByField(OrderFields.Total);
        }

        var sql = query.OrderByField(OrderFields.Id).Page(take: request.PageSize)
            .SelectFields(OrderFields.Id).ToSql(SqlDialect.Sqlite, Map);
        var command = new CommandDefinition(sql.Text, sql.ToDapperParameters(), cancellationToken: cancellationToken);
        return new SearchResult((await connection.QueryAsync<int>(command)).AsList());
    }
}
