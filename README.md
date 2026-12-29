# ZenPredicator

[日本語](README.ja.md) · [Getting started](docs/getting-started.md) · [API guide](docs/recipes.md) · [Benchmarks](#benchmark-results) · [AI index](llms.txt)

Define a search once in C# and use it with EF Core, Dapper and ADO.NET on .NET 10 and .NET 11.

```csharp
static ScopedFilter<Order> Search(int tenantId, string? number)
{
    var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, tenantId);
    var search = Filter.For<Order>().ContainsIfSpecified(OrderFields.Number, number);
    return ScopedFilter<Order>.Create(tenant, search);
}
```

Leaving out the order number still restricts the search to one tenant.
ZenPredicator translates the same filter into an expression for EF Core and parameterized SQL for Dapper and ADO.NET. [Run the query all three ways](#keep-the-tenant-boundary-separate).

The [benchmarks](#benchmark-results) below exclude database I/O. Times are means for .NET 10 and .NET 11, respectively.

- Given a prepared predicate, compiling a template with `SqlTemplate.Compile` and rendering the first statement (P07-first) took 31.59 ns / 32.03 ns and 288 B on each runtime. Reusing the same SQL shape (P07-compiled) took **4.40 ns / 4.39 ns and 0 B**.
- For a search with nullable inequality and literal LIKE escaping (P10), retrieving SQL and creating a binder with a generated plan took **16.27 ns / 14.77 ns and 40 B**. Handwritten code was faster than building a new dynamic filter on each call.

## Choose a package

| Package | Use |
|---|---|
| [`ZenPredicator.Abstractions`](https://www.nuget.org/packages/ZenPredicator.Abstractions/0.1.0) | Share `Optional<T>`, attributes, filter snapshots and `ISpecification<T>` in a domain model. |
| [`ZenPredicator`](https://www.nuget.org/packages/ZenPredicator/0.1.0) | Build filters and LINQ expressions. Includes the field generator and analyzer. |
| [`ZenPredicator.Sql`](https://www.nuget.org/packages/ZenPredicator.Sql/0.1.0) | Compile predicates and SELECT queries, bind ADO.NET commands and reuse SQL plans. |
| [`ZenPredicator.Dapper`](https://www.nuget.org/packages/ZenPredicator.Dapper/0.1.0) | Pass a predicate's parameters directly to Dapper. |
| [`ZenPredicator.EntityFrameworkCore`](https://www.nuget.org/packages/ZenPredicator.EntityFrameworkCore/0.1.0) | Extract column metadata and converters from EF Core 10 or 11 and apply queries to `IQueryable<T>`. |
| [`ZenPredicator.CodeFixes`](https://www.nuget.org/packages/ZenPredicator.CodeFixes/0.1.0) | Use editor fixes for grouping, generated fields and extracting a compiled predicate. Use `PrivateAssets="all"`. |

To share filters between EF Core and Dapper, install the two adapters and a matching database provider.

```sh
dotnet add package ZenPredicator.EntityFrameworkCore --version 0.1.0
dotnet add package ZenPredicator.Dapper --version 0.1.0
```

For expressions alone, run `dotnet add package ZenPredicator --version 0.1.0`.
The [SQLite walkthrough](docs/getting-started.md) includes exact provider versions and an executable sample for both runtimes.

Your application owns connections, transactions and result mapping. The runtime packages work without DI, Zendiator or ZenValidation.

[Generated queries](docs/generated-queries.md) · [Query contracts](docs/query-contract.md) · [Diagnostics](docs/diagnostics.md) · [Database and AOT compatibility](docs/compatibility.md) · [Measurements](docs/benchmarks.md)

## Keep the tenant boundary separate

The `Search` function above uses `OrderFields`, which the source generator creates from this model.

```csharp
using ZenPredicator;

[ZenEntity]
public sealed record Order(
    int Id,
    int TenantId,
    [property: System.ComponentModel.DataAnnotations.Schema.Column("order_no")] string Number);
```

A missing search term leaves the tenant condition intact. A percent sign in the term matches a literal percent sign.
Use `Like` for wildcards. For nullable inputs, `Optional<string?>.Specified(null)` means an explicit NULL search.
An empty filter throws on translation unless you choose a different policy.

With an open SQLite connection and an EF Core context using it, each of these calls reads the same order IDs.

```csharp
var filter = Search(7, "A-10%");
var page = new QuerySpec<Order>(filter).OrderByField(OrderFields.Id).Page(take: 10);

var efIds = await db.Orders.Apply(page).Select(o => o.Id).ToArrayAsync();

var map = db.Model.CreateEntityMap<Order>();
var sql = page.SelectFields(OrderFields.Id).ToSql(SqlDialect.Sqlite, map);
var dapperIds = await connection.QueryAsync<int>(sql.Text, sql.ToDapperParameters());

using var ado = connection.CreateCommand();
ado.CommandText = sql.Text;
sql.ApplyTo(ado);

var adoIds = new List<int>();
await using (var reader = await ado.ExecuteReaderAsync())
{
    while (await reader.ReadAsync()) adoIds.Add(reader.GetInt32(0));
}
```

The [standalone example](samples/StandaloneEfAndDapper/Program.cs) creates a SQLite database and compares the EF Core and Dapper results.
Reuse the map for the same model. Use `[Column("order_no")]` or configure the EF property when EF owns the column mapping.
The [CQRS example](samples/ZenEcosystemCqrs/SearchOrders.cs) uses optional validation and request dispatch.

## Generate a fixed plan

```csharp
public static partial class OrderQueries
{
    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, (int TenantId, int Id)> ByTenantAndId();
}
```

Match argument names and types to entity properties. The generator creates a conjunction of equality tests.
Use `OrderQueries.ByTenantAndId().GetSql(SqlDialectKind.Sqlite)` for the fixed predicate text and
`new OrderQueries.ByTenantAndIdParameters((7, 42), SqlDialectKind.Sqlite)` with Dapper.
Use `ToExpression((7, 42))` on the plan for EF.
Review the generated columns, templates, slots and NULL handling in `obj/ZenPredicatorPlan.md`.
Set `ZenPredicatorEmitPlan=false` to disable the Markdown output.

## Generate a SELECT and reuse command parameters

For the same `Order` model, use `[ZenQuery]` to generate a statement with a projection, ordering and a limit.
The query below combines a tenant restriction with a literal substring search on the mapped order number.

```csharp
public static partial class OrderQueries
{
    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id), Take = "Limit")]
    [ZenWhere(nameof(Order.Number), ZenOperator.Contains)]
    [ZenOrderBy(nameof(Order.Id))]
    public static partial CompiledQuery<Order, (int TenantId, string Number, int Limit)> Search();
}
```

With an open connection, prepare one binding per command. Supply new values before each execution.

```csharp
using var command = connection.CreateCommand();
var binding = OrderQueries.Search().Prepare(command, SqlDialectKind.Sqlite);
binding.Bind((7, "A-10%", 10));
var first = command.ExecuteScalar();
binding.Bind((8, "B", 10));
var second = command.ExecuteScalar();
```

`[ZenWhere]` supports `NotEqual`, `Contains`, `StartsWith`, `EndsWith`, `Between`, `In` and `NotIn`.
Equality is the default. Share the plan across requests. Keep each command and binding local to a single operation.
See [SQL output and argument types](docs/generated-queries.md) and the [working sample](samples/StandaloneEfAndDapper/Program.cs).

Use [`ZenPlan`](docs/generated-queries.md#define-a-fluent-plan-with-zenplan) when argument names differ from column properties
or a required tenant key has optional search terms. Write the conditions with typed selectors. Call the generated method to get SQL and bind the active parameters.

### What can I reuse?

- If optional filters change, keep a `SqlTemplate.Compile` result. It stores up to eight completed statements and checks parameter names on each miss.
- For one IN predicate, use `OrderFields.Id.In(ids).ToSql(dialect, map)`. Use `FrozenValues.Create(ids)` to share a snapshot across filters. If only a required key changes, call `PrepareWith` once and `Bind(key)` for each request.
- If an IN list stays the same, call `result.PrepareSets()` once. The returned result owns the values for a PostgreSQL array, SQL Server OPENJSON or SQLite json_each.
- If PostgreSQL integer keys change on every call, add `[ZenNpgsqlBinding]` to the generated query and call its `FindParameters.Prepare` helper for a method named `Find`. Eligible Npgsql commands use typed parameters.

[Run the example without a database server](docs/reusing-sql.md). Keep each binding with its own command.

## Database and runtime scope

EF Core and Dapper use the same filter on SQLite, PostgreSQL and SQL Server. The SQL Server comparisons use compatibility levels 150 and 160.
MySQL, MariaDB and Oracle have separate SQL dialects. See [provider semantics](docs/query-contract.md#provider-semantics) before using provider-specific features.
Use `RawSql` only for trusted fragments with numbered value placeholders. Unmapped columns and unsupported translations throw.

For [Native AOT](docs/compatibility.md#native-aot), use generated fields and fixed plans with ADO.NET or a typed Dapper.AOT command factory.
Regular Dapper's dynamic execution can produce trim and AOT warnings.
EF Core cannot precompile arbitrary [dynamically composed queries](https://learn.microsoft.com/ef/core/performance/nativeaot-and-precompiled-queries).

[MIT license](LICENSE)

## Benchmark results

[.NET 10](#net-10) · [.NET 11](#net-11) · [Measurement notes](#measurement-notes)

[Comparison boundaries and package versions](docs/benchmarks.md)

Measured on 2026-12-29 with ZenPredicator 0.1.0 in Release. Intel Core Ultra 7 258V, Windows 10.0.26300 x64, SDK 11.0.100,
.NET 10.0.16 and 11.0.0, workstation GC with interactive latency.
The paired runner alternates execution order across eight rounds. Each steady method gets at least 500 ms of timed warmup.
BenchmarkDotNet 0.16.0-preview.2 ran the P01–P13 operations separately.
The tables use logical CPUs 0–3. Separate measurements on CPUs 4–7 are excluded from these means.

Each cell shows **mean time / allocated bytes per operation**. A dash marks a combination outside the comparison.
These timings exclude database round trips, opening a connection and process startup. Compare setup and reuse separately.
The standard ZenPredicator row had the lowest mean and lowest or tied allocation across the 22 steady cases with other library baselines on both runtimes.
Treat overlapping timing ranges as inconclusive. Database latency depends on the provider.

### Where does generated code help?

The paired runner compared the standard path with handwritten controls in 50 steady cases.
We exclude the two constant lookups, P07-fixed and P12-static, from the tally because small timing differences there are inconclusive.
Of the other 48 cases, ZenPredicator had a lower mean time and no more allocation in 18 on .NET 10 and 18 on .NET 11.
See the [work per operation](docs/benchmarks.md#workloads) before choosing an API.

- P05 creates a fresh expression from a prepared input. P05-input includes building the filter. Both paths used fewer bytes and less time on average than the handwritten expression here.
- P08-prepared checks the command layout. Direct assignments through saved parameter references were faster. Alternating two warmed integer pairs allocated 0 B on the prepared path. With 65,536 different keys, SQLite used 48 B per call. Typed Npgsql parameters in P08-pg-typed used 0 B.

### .NET 10

#### Filter construction

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 26.56 ns / 64 B | 216.67 ns / 720 B | 324.42 ns / 1,128 B | — | 549.40 ns / 2,128 B | 389.25 ns / 1,128 B | 98.13 ns / 64 B |
| P02 | 132.64 ns / 376 B | 673.98 ns / 2,032 B | 1.97 µs / 5,376 B | 2.64 µs / 7,888 B | 2.89 µs / 9,416 B | — | — |
| P03 | 80.19 ns / 128 B | — | 752.62 ns / 2,376 B | — | 1.10 µs / 3,976 B | 5.37 µs / 11,296 B | — |

#### Specifications and expression trees

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 41.83 ns / 128 B | 324.15 ns / 1,048 B | 631.88 ns / 1,856 B | 787.16 ns / 2,584 B | 342.55 ns / 1,208 B | — |
| P05 | 53.06 ns / 248 B | 321.27 ns / 1,048 B | 619.82 ns / 1,856 B | 790.12 ns / 2,584 B | — | 1.06 µs / 2,760 B |

#### SQL generation and parameter binding

| Case | ZenPredicator 0.1.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 16.40 ns / 0 B | 2.07 ns / 0 B | — | 154.13 ns / 1,120 B | 488.26 ns / 1,648 B | 69.48 µs / 6,271 B | 3.23 µs / 13,785 B |
| P08 | 34.11 ns / 176 B | 22.03 ns / 176 B | 169.97 ns / 192 B | 216.17 ns / 344 B | 50.54 ns / 248 B | — | — |
| P10 | 128.98 ns / 192 B | 47.06 ns / 152 B | — | — | — | — | 10.74 µs / 42,489 B |
| P11-sql | 133.81 ns / 248 B | — | — | — | — | — | 3.95 µs / 17,009 B |

#### SELECT templates

| Case | ZenPredicator 0.1.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 25.37 ns / 160 B | 3.10 ns / 0 B | 162.55 ns / 1,160 B | 135.37 ns / 1,200 B | 118.68 ns / 1,232 B |

#### Query specification with paging

| Case | ZenPredicator 0.1.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 36.40 ns / 208 B | 461.08 ns / 1,680 B | 458.49 ns / 1,496 B | 62.32 ns / 720 B | 262.64 ns / 2,104 B |

#### Cached, uncached and generated plans

| Case | ZenPredicator 0.1.0 | ZenPredicator-new 0.1.0 | ZenPredicator-static 0.1.0 |
|---|---:|---:|---:|
| P05 | 53.06 ns / 248 B | 146.35 ns / 656 B | 218.78 ns / 504 B |
| P06 | 16.40 ns / 0 B | 118.09 ns / 360 B | — |
| P08 | 34.11 ns / 176 B | — | 31.77 ns / 176 B |
| P10 | 128.98 ns / 192 B | — | 16.27 ns / 40 B |

#### Generated fields and selector lambdas

| Case | ZenPredicator-generated 0.1.0 | ZenPredicator-lambda 0.1.0 | Hand |
|---|---:|---:|---:|
| P12 | 56.94 ns / 64 B | 448.65 ns / 1,296 B | 3.10 ns / 0 B |

#### Setup and changing inputs

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P05-input | 170.83 ns / 608 B | 321.89 ns / 1,048 B |
| P07-compile | 13.33 ns / 96 B | — |
| P07-first | 31.59 ns / 288 B | — |
| P07-compiled | 4.40 ns / 0 B | — |
| P07-rotation | 23.46 ns / 216 B | — |
| P07-fixed | 3.23 ns / 0 B | 3.13 ns / 0 B |
| P08-rebind | 29.53 ns / 48 B | 10.48 ns / 48 B |
| P08-ref | 20.67 ns / 0 B | 10.26 ns / 0 B |
| P08-ref-rebind | 13.66 ns / 0 B | 6.42 ns / 0 B |
| P08-setup | 45.29 ns / 264 B | 21.78 ns / 176 B |
| P08-prepared | 12.15 ns / 0 B | 9.09 ns / 48 B |
| P08-prepared-both | 14.35 ns / 0 B | 9.10 ns / 48 B |
| P08-prepared-distinct | 15.22 ns / 48 B | 9.01 ns / 48 B |
| P08-prepared-text | 8.03 ns / 0 B | 4.77 ns / 0 B |
| P12-static | 3.09 ns / 0 B | 3.06 ns / 0 B |

#### Npgsql integer parameters

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 59.97 ns / 584 B | 39.48 ns / 496 B |
| P08-pg-typed-setup | 53.88 ns / 496 B | 48.80 ns / 448 B |
| P08-pg-object | 15.59 ns / 48 B | 10.82 ns / 48 B |
| P08-pg-typed | 11.50 ns / 0 B | 3.63 ns / 0 B |

#### PostgreSQL IN lists

| Case | ZenPredicator 0.1.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 21.38 ns / 0 B | 49.52 ns / 24 B | 1.93 µs / 10,377 B |
| P09-PostgreSql-5 | 48.27 ns / 112 B | 47.14 ns / 48 B | 3.84 µs / 15,249 B |
| P09-PostgreSql-100 | 61.37 ns / 488 B | 57.62 ns / 424 B | 24.35 µs / 69,094 B |
| P09-PostgreSql-3000 | 584.79 ns / 12,088 B | 374.27 ns / 12,024 B | 1.17 ms / 1,797,853 B |

#### Preparing and reading 3,000 values

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 386.95 ns / 12,024 B | 366.56 ns / 12,024 B |
| P09-PostgreSql-3000-prepare | 19.53 ns / 24 B | 7.65 ns / 56 B |
| P09-PostgreSql-3000-prepared | 4.88 ns / 0 B | 3.59 ns / 0 B |
| P09-SqlServer-3000-payload | 9.47 µs / 27,816 B | 14.20 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 9.40 µs / 27,816 B | 13.92 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 4.87 ns / 0 B | 3.59 ns / 0 B |
| P09-Sqlite-3000-payload | 9.34 µs / 27,816 B | 13.90 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 9.38 µs / 27,816 B | 13.88 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 4.86 ns / 0 B | 3.55 ns / 0 B |

### .NET 11

#### Filter construction

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 23.34 ns / 64 B | 200.03 ns / 720 B | 306.75 ns / 1,128 B | — | 505.04 ns / 2,120 B | 333.68 ns / 1,120 B | 99.68 ns / 64 B |
| P02 | 113.07 ns / 376 B | 625.63 ns / 2,032 B | 1.82 µs / 5,376 B | 2.44 µs / 7,888 B | 2.65 µs / 9,368 B | — | — |
| P03 | 48.21 ns / 128 B | — | 662.69 ns / 2,376 B | — | 1.04 µs / 3,960 B | 4.77 µs / 11,272 B | — |

#### Specifications and expression trees

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 36.11 ns / 128 B | 300.15 ns / 1,048 B | 568.89 ns / 1,856 B | 716.94 ns / 2,584 B | 306.32 ns / 1,208 B | — |
| P05 | 50.18 ns / 248 B | 318.34 ns / 1,048 B | 586.99 ns / 1,856 B | 741.09 ns / 2,584 B | — | 985.05 ns / 2,760 B |

#### SQL generation and parameter binding

| Case | ZenPredicator 0.1.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 17.12 ns / 0 B | 2.07 ns / 0 B | — | 150.72 ns / 1,120 B | 452.23 ns / 1,648 B | 59.86 µs / 6,225 B | 3.30 µs / 13,363 B |
| P08 | 33.31 ns / 176 B | 22.43 ns / 176 B | 140.89 ns / 192 B | 185.38 ns / 344 B | 50.28 ns / 248 B | — | — |
| P10 | 108.27 ns / 192 B | 46.10 ns / 152 B | — | — | — | — | 10.64 µs / 41,953 B |
| P11-sql | 132.31 ns / 248 B | — | — | — | — | — | 3.79 µs / 16,457 B |

#### SELECT templates

| Case | ZenPredicator 0.1.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 23.58 ns / 160 B | 3.08 ns / 0 B | 158.53 ns / 1,160 B | 137.12 ns / 1,200 B | 118.22 ns / 1,232 B |

#### Query specification with paging

| Case | ZenPredicator 0.1.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 33.23 ns / 208 B | 435.13 ns / 1,680 B | 418.48 ns / 1,496 B | 60.99 ns / 720 B | 258.88 ns / 2,024 B |

#### Cached, uncached and generated plans

| Case | ZenPredicator 0.1.0 | ZenPredicator-new 0.1.0 | ZenPredicator-static 0.1.0 |
|---|---:|---:|---:|
| P05 | 50.18 ns / 248 B | 146.23 ns / 656 B | 183.51 ns / 504 B |
| P06 | 17.12 ns / 0 B | 117.87 ns / 360 B | — |
| P08 | 33.31 ns / 176 B | — | 30.58 ns / 176 B |
| P10 | 108.27 ns / 192 B | — | 14.77 ns / 40 B |

#### Generated fields and selector lambdas

| Case | ZenPredicator-generated 0.1.0 | ZenPredicator-lambda 0.1.0 | Hand |
|---|---:|---:|---:|
| P12 | 53.53 ns / 64 B | 442.71 ns / 1,296 B | 3.14 ns / 0 B |

#### Setup and changing inputs

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P05-input | 160.71 ns / 608 B | 302.12 ns / 1,048 B |
| P07-compile | 13.05 ns / 96 B | — |
| P07-first | 32.03 ns / 288 B | — |
| P07-compiled | 4.39 ns / 0 B | — |
| P07-rotation | 24.41 ns / 216 B | — |
| P07-fixed | 3.11 ns / 0 B | 3.08 ns / 0 B |
| P08-rebind | 24.75 ns / 48 B | 10.99 ns / 48 B |
| P08-ref | 19.71 ns / 0 B | 10.33 ns / 0 B |
| P08-ref-rebind | 13.57 ns / 0 B | 6.65 ns / 0 B |
| P08-setup | 47.32 ns / 264 B | 21.14 ns / 176 B |
| P08-prepared | 12.70 ns / 0 B | 9.13 ns / 48 B |
| P08-prepared-both | 14.43 ns / 0 B | 9.15 ns / 48 B |
| P08-prepared-distinct | 15.20 ns / 48 B | 9.17 ns / 48 B |
| P08-prepared-text | 8.08 ns / 0 B | 4.75 ns / 0 B |
| P12-static | 3.09 ns / 0 B | 3.09 ns / 0 B |

#### Npgsql integer parameters

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 63.68 ns / 584 B | 41.50 ns / 496 B |
| P08-pg-typed-setup | 66.82 ns / 512 B | 62.96 ns / 464 B |
| P08-pg-object | 17.12 ns / 48 B | 14.24 ns / 48 B |
| P08-pg-typed | 14.95 ns / 0 B | 8.24 ns / 0 B |

#### PostgreSQL IN lists

| Case | ZenPredicator 0.1.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 21.06 ns / 0 B | 46.86 ns / 24 B | 1.77 µs / 9,977 B |
| P09-PostgreSql-5 | 43.71 ns / 112 B | 45.55 ns / 48 B | 3.64 µs / 14,825 B |
| P09-PostgreSql-100 | 58.54 ns / 488 B | 54.21 ns / 424 B | 23.55 µs / 68,670 B |
| P09-PostgreSql-3000 | 580.72 ns / 12,088 B | 372.06 ns / 12,024 B | 1.15 ms / 1,797,420 B |

#### Preparing and reading 3,000 values

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 388.22 ns / 12,024 B | 368.24 ns / 12,024 B |
| P09-PostgreSql-3000-prepare | 20.64 ns / 24 B | 7.66 ns / 56 B |
| P09-PostgreSql-3000-prepared | 4.81 ns / 0 B | 3.53 ns / 0 B |
| P09-SqlServer-3000-payload | 9.49 µs / 27,816 B | 11.87 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 9.46 µs / 27,816 B | 11.80 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 4.77 ns / 0 B | 3.58 ns / 0 B |
| P09-Sqlite-3000-payload | 9.38 µs / 27,816 B | 11.90 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 9.42 µs / 27,816 B | 11.85 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 4.83 ns / 0 B | 3.57 ns / 0 B |

### Measurement notes

#### Filters and expressions

ZenPredicator uses generated field descriptors for these comparisons. P12 also measures expression selectors.
P01 builds one equality. P02 combines five conditions. P03 supplies two of ten optional inputs.
P04 reuses a specification with fresh values. P05 builds the expression from a prepared filter.
The hand-written baseline builds expression trees. DataFilters builds a field-name predicate.

#### SQL and parameters

P06 looks up a cached WHERE predicate. P08 binds two integers, including creation of the SQLite parameters.
P10 combines nullable inequality and literal LIKE escaping. P11-sql renders an ordered page.
The hand-written P06 and P07 controls return constant SQL.

P07 inserts the predicate into a SELECT template.

#### Query construction and reuse

P11 builds a specification with a filter, sort key, offset and limit.

The `new` columns bypass the plan cache. The `static` methods use source-generated plans. P10-static includes constructing the binder and escaping the search term.

P12 compares two generated field references with two selector lambdas. Both paths build a filter and render SQL.

#### Include setup and changing values

P07-fixed retrieves a complete SELECT. P12-static retrieves a predicate. P08-setup includes one preparation and the first bind.
P08-prepared changes the tenant. The `both` variant alternates two pairs. The `distinct` variant cycles through 65,536 keys.
Small timings vary with CPU load. Three other full runs on CPUs 0–3 measured the SQLite distinct pairs at 19.39 ns / 20.41 ns, 30.88 ns / 19.92 ns, 16.69 ns / 16.17 ns (.NET 10 / .NET 11), each at 48 B. The middle run overlapped another build. Rebinding one string took 9.84–11.76 ns on .NET 10 and 8.41–9.78 ns on .NET 11, with 0 B.
A new boxed integer still costs 24 B on this machine. P08-ref and P08-ref-rebind use one string and a reusable provider parameter.
The [allocation check](docs/benchmarks.md#interpret-the-samples) measured zero total bytes across 4,096 warmed calls for each of eight paths per runtime.
We also checked P07-compiled, P08-pg-typed and five prepared P09 payload paths, bringing the total to 15 zero-allocation paths per runtime.

P12-lambda includes the cost of creating two expression trees on every call. The table reports 1,296 B. In separate runs the same binaries also used 1,376 B or 1,408 B. Reuse generated fields to avoid building those selectors repeatedly.

P12-generated used either 64 B or 128 B with the same binaries when warmup order and duration changed. Measure this path under your workload.

#### What the reuse measurements include

P07-compile parses the template. P07-first includes parsing and the first render. P07-compiled reuses completed SQL.
P07-rotation cycles through 64 parameter prefixes in eight cache slots.
P08-pg compares object and typed Npgsql assignments. The setup rows include preparation and the first bind.
P08-setup returns the command. Retaining the binding for later calls can increase the initial allocation.
P09 includes the input snapshot and SQL lookup. The payload rows read ordinary parameter values. The prepare and prepared rows
measure preparing a result for reuse and reading its stored value, respectively.
