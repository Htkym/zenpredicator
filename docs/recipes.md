# ZenPredicator API guide for EF Core, Dapper and ADO.NET

ZenPredicator 0.2.0 targets .NET 10 and .NET 11. Import `ZenPredicator`. Use [the runnable SQLite sample](../samples/StandaloneEfAndDapper/Program.cs) to check a complete query. [日本語の導入手順](../README.ja.md) · [AI index](../llms.txt)

## Which NuGet package do I need?

| Goal | Package | First API to use |
|---|---|---|
| Build a typed filter for LINQ | [ZenPredicator](packages/ZenPredicator.md) | `Filter.For<Order>().Equal(x => x.Id, id)` |
| Define an optional value or a reusable specification in a domain project | [ZenPredicator.Abstractions](packages/ZenPredicator.Abstractions.md) | `Optional<T>`, `ISpecification<T>.ToFilter()` |
| Build SQL for an existing ADO.NET command | [ZenPredicator.Sql](packages/ZenPredicator.Sql.md) | `filter.ToSql(SqlDialect.Sqlite, map)` |
| Send the same search to Dapper | [ZenPredicator.Dapper](packages/ZenPredicator.Dapper.md) | `connection.QueryAsync<int>(sql.Text, sql.ToDapperParameters())` with a full SELECT |
| Query a DbSet or read relational mappings | [ZenPredicator.EntityFrameworkCore](packages/ZenPredicator.EntityFrameworkCore.md) | `db.Orders.Apply(filter)`, `db.Model.CreateEntityMap<Order>()` |
| Bind raw SQL values, group AND/OR conditions, use generated fields or extract a fixed SQL predicate | [ZenPredicator.CodeFixes](packages/ZenPredicator.CodeFixes.md) | `ZPRD0003`, `ZPRD0005`, `ZPRD0010` and optional [`ZPRD0012`](diagnostics.md#when-does-extract-compiled-predicate-appear) in a Roslyn editor |

The SQL package references the core. Both database adapters reference SQL. The core includes the incremental source generator and analyzer. Install a matching EF provider or an ADO.NET driver separately. [Installation and expected output](getting-started.md)

## How do I find API details from an AI coding assistant?

Each package includes a short `AGENTS.md` API reference and a `README.md` with installation steps. After restore, call the NuGet MCP tool `get_package_context` with the solution directory, package name and version. For example, use `ZenPredicator.Sql` and `0.2.0` for the [SQL API reference](api/ZenPredicator.Sql.md). The [versioned index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/llms.txt) links directly to all six references, the examples and the source.

## How do I keep tenant restrictions when the search is empty?

```csharp
using ZenPredicator;

var scope = Filter.For<Order>().Equal(x => x.TenantId, 7);
var optional = Filter.For<Order>().ContainsIfSpecified(x => x.Number, null);
var search = ScopedFilter<Order>.Create(scope, optional);
var data = new[] { new Order(1, 7, "A"), new Order(2, 8, "B") };
var match = data.AsQueryable().Where(search.ToExpression()).Single();
Console.WriteLine(match.Id);

public sealed record Order(int Id, int TenantId, string Number);
```

This prints `1`. Obtain the tenant ID from a trusted server-side context. Pass the scoped object to `Apply` or `ToSql`. Replace the optional part with `WithOptional`. The mandatory part stays in place.

| Search rule | API and behavior |
|---|---|
| Omit an unspecified value | `Optional<string?>.Unspecified` with `EqualIfSpecified` |
| Require NULL | `Optional<string?>.Specified(null)` with `EqualIfSpecified`, or `IsNull` |
| Preserve 0 and false | Supply the value explicitly with `Optional<T>.Specified` |
| Match literal `%` or `_` | `Contains`, `StartsWith` or `EndsWith` |
| Match a wildcard pattern | `Like` with a SQL dialect or EF adapter |
| Group alternatives | `AndGroup` and `OrGroup`. Ungrouped chains evaluate left to right. |
| Match an empty set | `In` matches no rows. `NotIn` matches every row. |
| Use an empty filter | Choose `EmptyFilterBehavior` explicitly. Translation throws by default. |

## Do I need a predicate or a whole SELECT?

| Input | Result | Execution |
|---|---|---|
| `filter.ToExpression()` | `Expression<Func<TEntity, bool>>` | `source.Where(expression)`. For EF provider-specific LIKE use `Apply`. |
| `filter.ToSql(dialect, map)` | `SqlPredicateResult` with condition-only `Text` | Use `WhereClause`, `AndClause` or `SqlTemplate.Apply` with a trusted template. |
| `spec.ToSql(dialect, map)` | `SqlPredicateResult` with a complete SELECT | Register a table on the map. Pass `Text` and the parameters to the driver. |
| `[ZenPredicate]` | `CompiledPredicate<TEntity, TArgs>` | `GetSql` returns a condition. `ToExpression(values)` builds an expression. |
| `[ZenPlan]` on `DefineFind` | `Find()` for a fixed predicate or `Find(args, dialect)` for optional conditions | [Map input properties by selector](generated-queries.md#define-a-fluent-plan-with-zenplan). For optional conditions use `Text` and `ApplyTo(command)`. |
| `[ZenQuery]` | `CompiledQuery<TEntity, TArgs>` | `GetSql` returns a SELECT. Use `Prepare` and `Bind` for a reused command. |

The first three rows suit variable conditions. The last two use a compile-time declaration and runtime arguments.
See [generated queries](generated-queries.md) for types, mappings, arrays and parameter lifetimes.

## How do I page, project and count rows?

- Start with `new QuerySpec<Order>(scoped)`. Use `OrderByField` and `Page(skip, take)` for offset paging. Add a unique tie-breaker.
- Use `SeekAfter` for a cursor. Keep the original filter when you need the total across all pages.
- `db.Orders.Apply(spec)` preserves entities for ordinary LINQ projections. `ApplyProjection` returns `IQueryable<object?[]>` for `SelectFields` and generated query specs.
- `spec.ForCount()` returns the filter without sort, selected fields or offset paging. A cursor restriction is part of the filter.
- Keep a single EF map per model configuration. [Provider semantics, converters, joins and keyset pagination](query-contract.md)

## Can I reuse a dynamic SQL template or IN list?

Use `SqlTemplate.Compile(template)` for repeated statement rendering and `result.PrepareSets()` for repeated values.
The first caches only SQL and plan metadata. The second keeps the actual values, so limit its lifetime accordingly.
Use `FrozenValues.Create(ids)` to share an input snapshot across predicates. When just the tenant changes, keep `OrderFields.Id.In(ids).PrepareWith(OrderFields.TenantId, dialect, map)` and call `Bind(tenantId)` for each command.
For varying PostgreSQL integer keys, `[ZenNpgsqlBinding]` on a generated `Find` method adds `FindParameters.Prepare(command)`.
See the [runnable Npgsql example and fallback rules](reusing-sql.md).

## Where do I troubleshoot?

- [Generator diagnostics and missing fields](diagnostics.md) cover invalid selectors, argument types and `obj/ZenPredicatorPlan.md`.
- [Provider and Native AOT compatibility](compatibility.md) covers database and driver differences.
- [Performance and allocation](benchmarks.md) explains how to interpret the [.NET 10 and .NET 11 comparisons](../README.md#benchmark-results).
