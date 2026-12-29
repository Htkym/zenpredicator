# Search the same SQLite database with EF Core and Dapper

This tutorial uses an in-memory database. Each run creates its own rows and discards them when the connection closes.

## Install from NuGet

Choose a project targeting .NET 10 or .NET 11. Use one of the following commands in an empty directory with the corresponding SDK.

```sh
dotnet new console --framework net10.0
dotnet add package Microsoft.EntityFrameworkCore.Sqlite --version 10.0.16
```

For .NET 11 use this pair of commands in its own directory.

```sh
dotnet new console --framework net11.0
dotnet add package Microsoft.EntityFrameworkCore.Sqlite --version 11.0.1
```

In either project install the two adapters.

```sh
dotnet add package ZenPredicator.EntityFrameworkCore --version 0.1.0
dotnet add package ZenPredicator.Dapper --version 0.1.0
```

Replace `Program.cs` with the [complete SQLite example](../samples/StandaloneEfAndDapper/Program.cs). Run `dotnet run -c Release`.
Both adapters bring in the core, SQL and the generator. If you only need LINQ expressions, [install just the core](packages/ZenPredicator.md).

## Run the sample from a checkout

Install the .NET 11 SDK and both runtimes. Run these commands from the repository root.

```sh
dotnet run --project samples/StandaloneEfAndDapper -c Release -f net10.0
dotnet run --project samples/StandaloneEfAndDapper -c Release -f net11.0
```

The [standalone sample](../samples/StandaloneEfAndDapper/Program.cs) inserts three orders.
Order 1 has a percent sign in its number. Order 2 has no percent sign. Order 3 belongs to another tenant.

The `[ZenEntity]` attribute generates `OrderFields` from the model.
Keep tenant 7 in the mandatory filter and put the search term in the optional filter.

```csharp
var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, 7);
var search = Filter.For<Order>().Contains(OrderFields.Number, "%");
var scoped = ScopedFilter<Order>.Create(tenant, search);
var page = new QuerySpec<Order>(scoped).OrderByField(OrderFields.Id).Page(take: 10);
```

`Contains` escapes the percent sign. Use `Like` when you intend to match a wildcard.
In an application, obtain the tenant ID from the authenticated user.

## Compare the two queries

Apply the page to the EF query. For Dapper, use the EF model to map `Number` to `order_no` and pass the parameters alongside the SQL.

```csharp
var efIds = await db.Orders.Apply(page).Select(order => order.Id).ToArrayAsync();
var map = db.Model.CreateEntityMap<Order>();
var sql = page.SelectFields(OrderFields.Id).ToSql(SqlDialect.Sqlite, map);
var dapperIds = await connection.QueryAsync<int>(sql.Text, sql.ToDapperParameters());
```

You should see `order_no` and parameter names in the SQL, followed by `EF Core and Dapper matched order 1.`
Reuse the map for queries against the same EF model.
If you apply a filter after other LINQ operators, pass the dialect explicitly, as in `query.Apply(scoped, SqlDialectKind.Sqlite)`.

## Reuse a generated SELECT

The same example declares `OrderQueries.Search()` with `[ZenQuery]`, `[ZenWhere]` and `[ZenOrderBy]`.
The projection and the generated Dapper parameters return order 1. A prepared ADO.NET command then switches
from tenant 7 to tenant 8. The second execution must return order 3. A mismatch stops the program.

See [generated queries](generated-queries.md) for the full SQL, parameter order and provider constraints.
Use the [API guide](recipes.md) to choose between a typed filter and a fixed plan.

## Try the optional CQRS integration

```sh
dotnet run --project samples/ZenEcosystemCqrs -c Release -f net10.0
dotnet run --project samples/ZenEcosystemCqrs -c Release -f net11.0
```

Only the [CQRS sample](../samples/ZenEcosystemCqrs/Program.cs) needs Zendiator 2.0.0 and ZenValidation 0.1.0.
Zendiator dispatches each request to the [search handler](../samples/ZenEcosystemCqrs/SearchOrders.cs).
The handler reuses a tenant specification from the request scope.
ZenValidation checks the amount range, a page size of 1 through 100, and the allowed sort keys `id` and `total`.
The handler chooses generated fields for the sort and uses the order ID to break ties.

Expect two valid results and four rejections.

```text
By total [2, 3], by ID [1, 2].
Rejected Minimum.
Rejected Maximum.
Rejected PageSize.
Rejected SortBy.
```

## Publish with Native AOT

Use the generated ADO.NET plan or a typed Dapper.AOT command factory. Check [provider and Native AOT compatibility](compatibility.md#native-aot) before publishing.
