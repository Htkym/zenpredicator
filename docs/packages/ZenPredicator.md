# ZenPredicator

Build immutable C# predicates with `Filter.For<T>()`, `ScopedFilter<T>` and LINQ expression trees. Includes a source generator for typed fields and Roslyn diagnostics. Add the SQL, Dapper or EF Core integration as needed.

Version 0.1.0 supports .NET 10 and .NET 11 projects. MIT license.

```sh
dotnet add package ZenPredicator --version 0.1.0
```

## Build a tenant-scoped LINQ predicate

```csharp
using ZenPredicator;

var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, 7);
var search = Filter.For<Order>().ContainsIfSpecified(OrderFields.Number, "A-");
var scope = ScopedFilter<Order>.Create(tenant, search);
var rows = new[] { new Order(7, "A-1"), new Order(8, "A-2") };
var result = rows.AsQueryable().Where(scope.ToExpression()).Single();
Console.WriteLine(result.Number);

[ZenEntity]
public sealed record Order(int TenantId, string Number);
```

The result is `A-1`. Use the authenticated tenant ID for the mandatory filter. A missing optional term leaves that condition in place. An empty filter throws on translation by default.

For a fixed list of order numbers, create `var saved = FrozenValues.Create(new[] { "A-1", "A-2" })` and use `Filter.For<Order>().In(OrderFields.Number, saved)` as the search filter. To match a different list, create another snapshot.

`[ZenEntity]` generates `OrderFields`. A lambda such as `x => x.TenantId` also works. Keep the value returned by every fluent call. The analyzer reports unsafe selectors and ambiguous grouping.

## Add a database adapter

- [ZenPredicator.Sql](https://www.nuget.org/packages/ZenPredicator.Sql/0.1.0) supplies `ToSql`, `[ZenQuery]` and `CompiledPredicate`.
- [ZenPredicator.Dapper](https://www.nuget.org/packages/ZenPredicator.Dapper/0.1.0) supplies `ToDapperParameters`.
- [ZenPredicator.EntityFrameworkCore](https://www.nuget.org/packages/ZenPredicator.EntityFrameworkCore/0.1.0) supplies `Apply`, `ApplyProjection` and `CreateEntityMap`.

The runtime needs no DI container. See the [standalone EF Core and Dapper example](https://github.com/Htkym/zenpredicator/blob/v0.1.0/samples/StandaloneEfAndDapper/Program.cs).

## Documentation

[ZenPredicator reference](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/api/ZenPredicator.md) · [API guide](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/recipes.md) · [日本語](https://github.com/Htkym/zenpredicator/blob/v0.1.0/README.ja.md) · [AI index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/llms.txt) · [Issues](https://github.com/Htkym/zenpredicator/issues)
