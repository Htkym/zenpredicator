# ZenPredicator.Sql

Generate parameterized SQL WHERE clauses and SELECT queries for ADO.NET. Supports reusable command parameters, paging and generated queries for SQL Server, PostgreSQL, SQLite, MySQL, MariaDB and Oracle.

Version 0.1.0 supports .NET 10 and .NET 11 projects. MIT license.

```sh
dotnet add package ZenPredicator.Sql --version 0.1.0
```

## Generate a parameterized WHERE clause

```csharp
using ZenPredicator;

var filter = Filter.For<Order>().Equal(OrderFields.TenantId, 7)
    .Contains(OrderFields.Number, "10%");
var result = filter.ToSql(SqlDialect.Sqlite);
Console.WriteLine(result.WhereClause);
Console.WriteLine(result.Parameters.Count);

[ZenEntity]
public sealed record Order(int TenantId, string Number);
```

The SQL contains two placeholders. `Contains` treats `%` as text. Set `command.CommandText` from trusted SQL plus `result.WhereClause` and call `result.ApplyTo(command)`. `QuerySpec<T>.ToSql` creates a complete SELECT when the map includes the table.

## Bind changing inputs to one ADO.NET command

Use `[ZenQuery]` for a fixed SELECT or `[ZenPredicate]` for a fixed WHERE expression. Call `plan.Prepare(command, dialect)` once, then `binding.Bind(input)` before each execution. Keep the binding local to that command. A predicate leaves the surrounding SQL to the caller.

Use `[ZenPlan]` and `IQueryPlan<TEntity, TArgs>` for different input names or a mandatory tenant key with optional conditions. The [SQLite example](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/generated-queries.md#define-a-fluent-plan-with-zenplan) uses a literal substring search.

The [generated query guide](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/generated-queries.md) covers arrays, ranges, NULLs and paging. Check [dialect requirements](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/query-contract.md#provider-semantics) for SQLite decimal comparisons, SQL Server OPENJSON, PostgreSQL arrays, MySQL, MariaDB and Oracle.

## Reuse templates, sets and typed PostgreSQL parameters

For a `string[] numbers` input, use `OrderFields.Number.In(numbers).ToSql(dialect, map)` for a single list condition. `FrozenValues.Create(numbers)` takes one snapshot for multiple predicates. If only a tenant key changes, prepare `OrderFields.Number.In(numbers).PrepareWith(OrderFields.TenantId, dialect, map)` and call `Bind(tenantId)` for each operation.

Keep a `SqlTemplate.Compile(template)` result for recurring statements. Call `result.PrepareSets()` to reuse a particular list of values with PostgreSQL arrays, SQL Server OPENJSON or SQLite json_each. For changing integer keys, `[ZenNpgsqlBinding]` enables typed Npgsql parameters on eligible generated queries. [Run the example without a server](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/reusing-sql.md).

## Documentation

[ZenPredicator.Sql reference](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/api/ZenPredicator.Sql.md) · [API guide](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/recipes.md) · [日本語](https://github.com/Htkym/zenpredicator/blob/v0.1.0/README.ja.md) · [AI index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/llms.txt) · [Issues](https://github.com/Htkym/zenpredicator/issues)
