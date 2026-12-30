using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ZenMapper;
using Zendiator;
using ZenPredicator;
using ZenValidation;

namespace ZenEcosystemCqrs;

[ZenEntity]
public sealed record Order(int Id, int TenantId, int Total)
{
    public Order() : this(0, 0, 0) { }
}

public sealed class OrderDto
{
    public int Id { get; set; }
    public int Total { get; set; }
}

public sealed class Orders : Profile
{
    public Orders() => CreateMap<Order, OrderDto>();
}

public sealed class OrdersDb(SqliteConnection connection) : DbContext
{
    public DbSet<Order> Orders => Set<Order>();
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSqlite(connection);
}

public sealed class TenantOrders(int tenantId) : ISpecification<Order>
{
    private readonly Filter<Order> tenant = Filter.For<Order>().Equal(OrderFields.TenantId, tenantId);
    public Filter<Order> ToFilter() => tenant;
}

public sealed record SearchOrders(int Minimum, int Maximum, int PageSize, string SortBy) : IRequest<SearchResult>;
public sealed record SearchResult(IReadOnlyList<OrderDto> Orders, string? InvalidField = null);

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
public sealed class SearchHandler(OrdersDb db, ISpecification<Order> tenant)
    : IRequestHandler<SearchOrders, SearchResult>
{
    public async ValueTask<SearchResult> HandleAsync(SearchOrders request, CancellationToken cancellationToken)
    {
        var range = Filter.For<Order>().Between(OrderFields.Total, request.Minimum, request.Maximum);
        var scoped = ScopedFilter<Order>.Create(tenant.ToFilter(), range);
        var query = new QuerySpec<Order>(scoped);
        if (request.SortBy == "total")
        {
            query = query.OrderByField(OrderFields.Total);
        }

        var page = query.OrderByField(OrderFields.Id).Page(take: request.PageSize);
        var ef = await db.Orders.AsNoTracking().Apply(page).ToArrayAsync(cancellationToken);
        var sql = page.ToSql(SqlDialect.Sqlite, db.Model.CreateEntityMap<Order>());
        var command = new CommandDefinition(sql.Text, sql.ToDapperParameters(), cancellationToken: cancellationToken);
        var rows = await db.Database.GetDbConnection().QueryAsync<Order>(command);
        if (!ef.SequenceEqual(rows)) throw new InvalidOperationException("EF Core and Dapper returned different orders.");
        return new SearchResult(ef.Select(OrdersMaps.MapToOrderDto).ToArray());
    }
}
