# ZenPredicator 0.2.0

C# reference for .NET 10 and .NET 11 projects. [Install ZenPredicator and see the example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/packages/ZenPredicator.md) · [Documentation index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/llms.txt)

## Build immutable filters for LINQ and database adapters

- `Filter.For<TEntity>()` returns an empty `Filter<TEntity>`. Every fluent operation returns a new filter or the unchanged input. Keep that return value.
- `[ZenEntity]` on `Order` generates `OrderFields`. Use `Filter.For<Order>().Equal(OrderFields.Id, id)` or `Filter.For<Order>().Equal(x => x.Id, id)`. A selector must be a member path.
- `ScopedFilter<Order>.Create(tenantFilter, optionalFilter)` preserves a mandatory condition. Supply the authenticated tenant ID. Use `WithOptional` when replacing the search terms.
- `ToExpression()` returns `Expression<Func<TEntity, bool>>`. Pass the expression to `Where`. An empty filter throws by default. SQL-only raw fragments cannot become LINQ expressions.
- `FrozenValues.Create(ids)` takes one private snapshot. Reuse it with `filter.In(field, snapshot)` or `NotIn` across filters. Use values without managed references, strings or byte arrays. `Count` includes `NullCount`.
- `AndGroup` and `OrGroup` control precedence. `Contains` takes literal text. `Like` requires a translation provider.
- `QuerySpec<T>` adds ordering, paging, keyset cursors and selected fields. `ForCount()` returns a filter retaining any cursor restriction.

The generator and diagnostics ship here. Add `ZenPredicator.Sql` for compiled plans, `ZenPredicator.Dapper` for parameter binding, or `ZenPredicator.EntityFrameworkCore` for `IQueryable` adapters.

[API lookup](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/recipes.md) · [ZPRD diagnostics](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/diagnostics.md)
