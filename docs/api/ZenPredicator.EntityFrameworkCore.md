# ZenPredicator.EntityFrameworkCore 0.2.0

C# reference for .NET 10 and .NET 11 projects. [Install ZenPredicator.EntityFrameworkCore and see the example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/packages/ZenPredicator.EntityFrameworkCore.md) · [Documentation index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/llms.txt)

## Share filters and mappings between EF Core and parameterized SQL

Import `Microsoft.EntityFrameworkCore` and `ZenPredicator`. Add a matching relational provider for EF Core 10 or 11.

- `db.Orders.Apply(filter)` accepts a filter or a scoped filter. The result is `IQueryable<Order>`. Leave expressions intact for server translation. When the provider cannot be inferred from a composed query, supply `SqlDialectKind` explicitly.
- `db.Orders.Apply(spec)` handles an unprojected `QuerySpec<Order>`. Chain a typed LINQ `Select` as needed. Use `ApplyProjection(spec)` for `SelectFields` or a generated `plan.ToQuerySpec(args)`. Its rows are `object?[]` in the selected order.
- `db.Model.CreateEntityMap<Order>()` reads relational metadata and value converters. Reuse it with the same EF model. Pass it to `ToSql` for the dynamic SQL path. Generated fixed SQL uses attributes and declared identifiers.
- `spec.ForCount()` removes ordering, selected fields and offset paging. Cursor restrictions remain part of the filter. Use a unique key for stable pages.
- SQLite decimal ordering relies on `EF_DECIMAL`. Dynamic EF queries are outside the Native AOT precompiled query check.

[SQLite walkthrough](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/getting-started.md) · [Mappings and paging](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/query-contract.md)
