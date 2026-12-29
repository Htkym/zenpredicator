using System.ComponentModel.DataAnnotations.Schema;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ZenPredicator;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
await using var db = new OrdersDb(connection);
await db.Database.EnsureCreatedAsync();
db.Orders.AddRange(new Order(1, 7, "A-10%"), new Order(2, 7, "A-100"), new Order(3, 8, "B-10%"));
await db.SaveChangesAsync();

var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, 7);
var search = Filter.For<Order>().Contains(OrderFields.Number, "%");
var scoped = ScopedFilter<Order>.Create(tenant, search);
var page = new QuerySpec<Order>(scoped).OrderByField(OrderFields.Id).Page(take: 10);

var efIds = await db.Orders.Apply(page).Select(order => order.Id).ToArrayAsync();
var map = db.Model.CreateEntityMap<Order>();
var sql = page.SelectFields(OrderFields.Id).ToSql(SqlDialect.Sqlite, map);
var dapperIds = await connection.QueryAsync<int>(sql.Text, sql.ToDapperParameters());

if (efIds is not [1] || !efIds.SequenceEqual(dapperIds))
{
    throw new InvalidOperationException("Both queries must return only order 1.");
}

var plan = OrderQueries.Search();
const SqlDialectKind dialect = SqlDialectKind.Sqlite;
var input = (TenantId: 7, Number: "%", Limit: 10);
var projected = await db.Orders.ApplyProjection(plan.ToQuerySpec(input)).ToArrayAsync();
var generated = await connection.QueryAsync<int>(plan.GetSql(dialect), new OrderQueries.SearchParameters(input, dialect));
if (projected is not [[1]] || !efIds.SequenceEqual(generated))
{
    throw new InvalidOperationException("The generated search must match the dynamic filter.");
}

await using var command = connection.CreateCommand();
var binding = plan.Prepare(command, dialect);
binding.Bind(input);
if (await command.ExecuteScalarAsync() is not 1L) throw new InvalidOperationException("Expected order 1.");
binding.Bind((8, "%", 10));
if (await command.ExecuteScalarAsync() is not 3L) throw new InvalidOperationException("Expected order 3.");

Console.WriteLine(sql.Text);
Console.WriteLine($"EF Core and Dapper matched order {efIds[0]}.");

[ZenEntity]
internal sealed record Order(int Id, int TenantId, [property: Column("order_no")] string Number);

internal static partial class OrderQueries
{
    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id), Take = "Limit")]
    [ZenWhere(nameof(Order.Number), ZenOperator.Contains)]
    [ZenOrderBy(nameof(Order.Id))]
    internal static partial CompiledQuery<Order, (int TenantId, string Number, int Limit)> Search();
}

internal sealed class OrdersDb(SqliteConnection connection) : DbContext
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(connection);
}
