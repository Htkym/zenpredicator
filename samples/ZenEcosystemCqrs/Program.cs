using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using ZenPredicator;
using ZenEcosystemCqrs;

var services = new ServiceCollection();
services.AddScoped(_ => new SqliteConnection("Data Source=:memory:"));
services.AddScoped<OrdersDb>();
services.AddScoped<ISpecification<Order>>(_ => new TenantOrders(7));
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var connection = scope.ServiceProvider.GetRequiredService<SqliteConnection>();
await connection.OpenAsync();
var db = scope.ServiceProvider.GetRequiredService<OrdersDb>();
await db.Database.EnsureCreatedAsync();
db.Orders.AddRange(new Order(1, 7, 70), new Order(2, 7, 20), new Order(3, 7, 30),
    new Order(4, 8, 25), new Order(5, 7, 10));
await db.SaveChangesAsync();

var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
ValueTask<SearchResult> Search(SearchOrders input)
{
    var validation = SearchValidator.ValidateFirst(input);
    return validation.IsValid
        ? mediator.SendAsync(input)
        : ValueTask.FromResult(new SearchResult([], validation[0].PropertyPath));
}

var request = new SearchOrders(20, 80, 2, "total");
var byTotal = await Search(request);
var byId = await Search(request with { SortBy = "id" });
if (byTotal.Orders is not [{ Id: 2, Total: 20 }, { Id: 3, Total: 30 }] ||
    byId.Orders is not [{ Id: 1, Total: 70 }, { Id: 2, Total: 20 }])
{
    throw new InvalidOperationException("Unexpected scoped results.");
}

Console.WriteLine($"By total [{string.Join(", ", byTotal.Orders.Select(x => x.Id))}], by ID [{string.Join(", ", byId.Orders.Select(x => x.Id))}].");
foreach (var (invalid, field) in new[]
{
    (request with { Minimum = -1 }, nameof(SearchOrders.Minimum)),
    (request with { Maximum = 10 }, nameof(SearchOrders.Maximum)),
    (request with { PageSize = 101 }, nameof(SearchOrders.PageSize)),
    (request with { SortBy = "tenant" }, nameof(SearchOrders.SortBy))
})
{
    var result = await Search(invalid);
    if (result.InvalidField != field || result.Orders.Count != 0)
    {
        throw new InvalidOperationException($"Expected rejection of {field}.");
    }

    Console.WriteLine($"Rejected {field}.");
}
