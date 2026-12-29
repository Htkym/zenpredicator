using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using ZenPredicator;
using ZenEcosystemCqrs;

var services = new ServiceCollection();
services.AddScoped(_ => new SqliteConnection("Data Source=:memory:"));
services.AddScoped<ISpecification<Order>>(_ => new TenantOrders(7));
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var connection = scope.ServiceProvider.GetRequiredService<SqliteConnection>();
await connection.OpenAsync();
await connection.ExecuteAsync("CREATE TABLE Orders (Id INTEGER PRIMARY KEY, TenantId INTEGER, Total INTEGER)");
await connection.ExecuteAsync("INSERT INTO Orders VALUES (@Id, @TenantId, @Total)", new Order[]
{
    new(1, 7, 70), new(2, 7, 20), new(3, 7, 30), new(4, 8, 25), new(5, 7, 10)
});

var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
var request = new SearchOrders(20, 80, 2, "total");
var byTotal = await mediator.SendAsync(request);
var byId = await mediator.SendAsync(request with { SortBy = "id" });
if (byTotal.Ids is not [2, 3] || byId.Ids is not [1, 2])
{
    throw new InvalidOperationException("Unexpected scoped results.");
}

Console.WriteLine($"By total [{string.Join(", ", byTotal.Ids)}], by ID [{string.Join(", ", byId.Ids)}].");
foreach (var (invalid, field) in new[]
{
    (request with { Minimum = -1 }, nameof(SearchOrders.Minimum)),
    (request with { Maximum = 10 }, nameof(SearchOrders.Maximum)),
    (request with { PageSize = 101 }, nameof(SearchOrders.PageSize)),
    (request with { SortBy = "tenant" }, nameof(SearchOrders.SortBy))
})
{
    var result = await mediator.SendAsync(invalid);
    if (result.InvalidField != field || result.Ids.Count != 0)
    {
        throw new InvalidOperationException($"Expected rejection of {field}.");
    }

    Console.WriteLine($"Rejected {field}.");
}
