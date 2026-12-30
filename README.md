# ZenPredicator

[日本語](README.ja.md) · [Getting started](docs/getting-started.md) · [API guide](docs/recipes.md) · [Benchmarks](#benchmark-results) · [AI index](llms.txt)

If you update EF Core’s `Where` but miss the Dapper SQL, the same search can show different orders.
ZenPredicator turns **one immutable filter into an EF Core expression and parameterized SQL for Dapper or ADO.NET** on .NET 10 and 11.

| What can go wrong | How to keep both reads consistent |
|---|---|
| An empty search exposes another tenant’s orders | Pass the authenticated tenant condition to `ScopedFilter<T>.Create` as the mandatory filter. |
| Searching for `10%` also finds `100` | Use `Contains(OrderFields.Number, "10%")` for literal text and `Like` for wildcards. |
| SQL `<> 3` drops NULL rows that C# `Priority != 3` keeps | The default CLR-compatible comparison includes those rows. |
| Handwritten SQL misses a change to `[Column("order_no")]` or a `ValueConverter` | Read column names and conversions from `db.Model.CreateEntityMap<Order>()`. |
| A request cannot distinguish an omitted field from `IS NULL` | Use an unspecified `Optional<T>` to omit the condition and `Optional<string?>.Specified(null)` to match NULL. |

```csharp
static ScopedFilter<Order> Search(int tenantId, string? number)
{
    var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, tenantId);
    var search = Filter.For<Order>().ContainsIfSpecified(OrderFields.Number, number);
    return ScopedFilter<Order>.Create(tenant, search);
}
```

Developers and AI agents can check [ZPRD0001–ZPRD0012](docs/diagnostics.md) and review generated SQL and parameter slots in `obj/ZenPredicatorPlan.md`. [Run the search three ways](#keep-the-tenant-boundary-separate).

## Choose a package

| Package | Use |
|---|---|
| [`ZenPredicator.Abstractions`](https://www.nuget.org/packages/ZenPredicator.Abstractions/0.2.0) | Share `Optional<T>`, attributes, filter snapshots and `ISpecification<T>` in a domain model. |
| [`ZenPredicator`](https://www.nuget.org/packages/ZenPredicator/0.2.0) | Build filters and LINQ expressions. Includes the field generator and analyzer. |
| [`ZenPredicator.Sql`](https://www.nuget.org/packages/ZenPredicator.Sql/0.2.0) | Compile predicates and SELECT queries, bind ADO.NET commands and reuse SQL plans. |
| [`ZenPredicator.Dapper`](https://www.nuget.org/packages/ZenPredicator.Dapper/0.2.0) | Pass a predicate's parameters directly to Dapper. |
| [`ZenPredicator.EntityFrameworkCore`](https://www.nuget.org/packages/ZenPredicator.EntityFrameworkCore/0.2.0) | Extract column metadata and converters from EF Core 10 or 11 and apply queries to `IQueryable<T>`. |
| [`ZenPredicator.CodeFixes`](https://www.nuget.org/packages/ZenPredicator.CodeFixes/0.2.0) | Bind interpolated SQL values, group conditions, use generated fields or extract a compiled predicate. Use `PrivateAssets="all"`. |

To share filters between EF Core and Dapper, install the two adapters and a matching database provider.

```sh
dotnet add package ZenPredicator.EntityFrameworkCore --version 0.2.0
dotnet add package ZenPredicator.Dapper --version 0.2.0
```

For expressions alone, run `dotnet add package ZenPredicator --version 0.2.0`.
The [SQLite walkthrough](docs/getting-started.md) includes exact provider versions and an executable sample for both runtimes.

The runtime packages work independently of Zendiator, ZenValidation and ZenMapper.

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
The [CQRS example](samples/ZenEcosystemCqrs/SearchOrders.cs) validates input with ZenValidation, dispatches with Zendiator, checks EF Core against Dapper and maps the orders to DTOs with ZenMapper.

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

## Boundaries and non-goals

Your application owns connections, transactions and result mapping. You can use a specification without introducing a repository base class or DI.
Share generated plans and the map for a given model. Plans do not cache request values. Keep bound expressions and commands local to each request.
EF Core map extraction does not support table-per-type (TPT) inheritance or shadow properties.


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

Measured on 2026-12-30 with ZenPredicator 0.2.0 in Release. Intel Core Ultra 7 258V, Windows 10.0.26300 x64, SDK 11.0.100,
.NET 10.0.16 and 11.0.0, workstation GC with interactive latency.
The paired runner alternates execution order across eight rounds. Each steady method gets at least 500 ms of timed warmup.
BenchmarkDotNet 0.16.0-preview.2 ran the P01–P13 operations separately.
The tables use logical CPUs 0–3.

Each cell shows **mean time / allocated bytes per operation**. A dash marks a combination outside the comparison.
These timings exclude database round trips, opening a connection and process startup. Compare setup and reuse separately.
In the paired run, the standard ZenPredicator path had the lowest mean time and the lowest or tied allocation in all 22 steady cases with other libraries on both runtimes.
Treat overlapping timing ranges as inconclusive. Database latency depends on the provider.

### Specifications and generated plans

For the two-condition specification (P04), ZenPredicator allocated **128 B** per call and Ardalis.Specification allocated **1,208 B**.
Building an ordered page (P11) took **34.96 ns vs. 464.16 ns** on .NET 10 and **64.39 ns vs. 907.60 ns** on .NET 11.
These comparisons measure construction. The libraries expose different query models.

For a new pair of arguments on every call, the generated predicate (P05, `ZenPredicator-static`) allocated **440 B** on both runtimes. Building the filter and converting it to an expression (P05-input) allocated **608 B**.

The paired runner compared the standard path with handwritten controls in 50 steady cases.
We exclude the two constant lookups, P07-fixed and P12-static, from the tally because small timing differences there are inconclusive.
Of the other 48 cases, ZenPredicator had a lower mean time and no more allocation in 18 on .NET 10 and 19 on .NET 11.
See the [work per operation](docs/benchmarks.md#workloads) before choosing an API.

- Standard P05 rebuilds an expression from an already bound filter, while `ZenPredicator-static` binds fresh arguments on every call, as P05-input does. P05-spec measures `ToQuerySpec` on a generated SELECT plan, including the filter and projection.
- P08-prepared checks the command layout. Direct assignments through saved parameter references were faster. Alternating two warmed integer pairs allocated 0 B on the prepared path. With 65,536 different keys, SQLite used 48 B per call. Typed Npgsql parameters in P08-pg-typed used 0 B.

### .NET 10

#### Filter construction

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 28.54 ns / 64 B | 234.08 ns / 720 B | 357.50 ns / 1,128 B | — | 589.26 ns / 2,128 B | 413.16 ns / 1,128 B | 101.65 ns / 64 B |
| P02 | 142.59 ns / 376 B | 713.90 ns / 2,032 B | 2.07 µs / 5,376 B | 2.78 µs / 7,984 B | 3.03 µs / 9,416 B | — | — |
| P03 | 58.06 ns / 128 B | — | 745.68 ns / 2,376 B | — | 1.13 µs / 3,976 B | 5.92 µs / 11,456 B | — |

#### Specifications and expression trees

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 43.75 ns / 128 B | 336.81 ns / 1,048 B | 642.27 ns / 1,856 B | 849.55 ns / 2,632 B | 356.19 ns / 1,208 B | — |
| P05 | 53.28 ns / 248 B | 331.15 ns / 1,048 B | 637.13 ns / 1,856 B | 823.74 ns / 2,632 B | — | 1.07 µs / 2,760 B |

#### SQL generation and parameter binding

| Case | ZenPredicator 0.2.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 18.33 ns / 0 B | 1.98 ns / 0 B | — | 162.49 ns / 1,120 B | 493.35 ns / 1,648 B | 77.28 µs / 6,271 B | 3.35 µs / 13,785 B |
| P08 | 36.13 ns / 176 B | 25.19 ns / 176 B | 183.67 ns / 192 B | 234.15 ns / 344 B | 55.10 ns / 248 B | — | — |
| P10 | 116.48 ns / 192 B | 48.75 ns / 152 B | — | — | — | — | 11.30 µs / 42,489 B |
| P11-sql | 132.80 ns / 248 B | — | — | — | — | — | 3.97 µs / 17,009 B |

#### SELECT templates

| Case | ZenPredicator 0.2.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 25.38 ns / 160 B | 3.16 ns / 0 B | 166.62 ns / 1,160 B | 138.00 ns / 1,200 B | 122.40 ns / 1,232 B |

#### Query specification with paging

| Case | ZenPredicator 0.2.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 34.96 ns / 208 B | 462.87 ns / 1,680 B | 464.16 ns / 1,496 B | 61.32 ns / 720 B | 258.96 ns / 2,104 B |

#### Cached, uncached and generated plans

| Case | ZenPredicator 0.2.0 | ZenPredicator-new 0.2.0 | ZenPredicator-static 0.2.0 |
|---|---:|---:|---:|
| P05 | 53.28 ns / 248 B | 150.85 ns / 656 B | 82.65 ns / 440 B |
| P06 | 18.33 ns / 0 B | 120.35 ns / 360 B | — |
| P08 | 36.13 ns / 176 B | — | 34.77 ns / 176 B |
| P10 | 116.48 ns / 192 B | — | 17.39 ns / 40 B |

#### Generated fields and selector lambdas

| Case | ZenPredicator-generated 0.2.0 | ZenPredicator-lambda 0.2.0 | Hand |
|---|---:|---:|---:|
| P12 | 57.81 ns / 64 B | 479.81 ns / 1,296 B | 3.15 ns / 0 B |

#### Setup and changing inputs

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P05-input | 171.63 ns / 608 B | 337.19 ns / 1,048 B |
| P05-spec | 55.41 ns / 240 B | — |
| P07-compile | 13.57 ns / 96 B | — |
| P07-first | 32.50 ns / 288 B | — |
| P07-compiled | 4.37 ns / 0 B | — |
| P07-rotation | 23.73 ns / 216 B | — |
| P07-fixed | 3.20 ns / 0 B | 3.18 ns / 0 B |
| P08-rebind | 29.88 ns / 48 B | 13.22 ns / 48 B |
| P08-ref | 21.97 ns / 0 B | 11.05 ns / 0 B |
| P08-ref-rebind | 14.02 ns / 0 B | 6.66 ns / 0 B |
| P08-setup | 47.09 ns / 264 B | 22.96 ns / 176 B |
| P08-prepared | 13.37 ns / 0 B | 10.06 ns / 48 B |
| P08-prepared-both | 15.08 ns / 0 B | 9.63 ns / 48 B |
| P08-prepared-distinct | 15.77 ns / 48 B | 9.27 ns / 48 B |
| P08-prepared-text | 8.23 ns / 0 B | 4.80 ns / 0 B |
| P12-static | 3.17 ns / 0 B | 3.18 ns / 0 B |

#### Npgsql integer parameters

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 62.55 ns / 584 B | 41.99 ns / 496 B |
| P08-pg-typed-setup | 55.52 ns / 496 B | 50.75 ns / 448 B |
| P08-pg-object | 16.10 ns / 48 B | 10.83 ns / 48 B |
| P08-pg-typed | 11.52 ns / 0 B | 3.66 ns / 0 B |

#### PostgreSQL IN lists

| Case | ZenPredicator 0.2.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 20.12 ns / 0 B | 53.29 ns / 24 B | 1.88 µs / 10,377 B |
| P09-PostgreSql-5 | 53.61 ns / 112 B | 61.43 ns / 48 B | 4.94 µs / 15,249 B |
| P09-PostgreSql-100 | 66.34 ns / 488 B | 60.73 ns / 424 B | 27.96 µs / 69,094 B |
| P09-PostgreSql-3000 | 509.54 ns / 12,088 B | 369.41 ns / 12,024 B | 1.12 ms / 1,797,844 B |

#### Preparing and reading 3,000 values

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 397.13 ns / 12,024 B | 369.97 ns / 12,024 B |
| P09-PostgreSql-3000-prepare | 20.27 ns / 24 B | 8.63 ns / 56 B |
| P09-PostgreSql-3000-prepared | 5.10 ns / 0 B | 3.73 ns / 0 B |
| P09-SqlServer-3000-payload | 9.57 µs / 27,816 B | 15.39 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 9.80 µs / 27,816 B | 15.03 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 4.95 ns / 0 B | 3.59 ns / 0 B |
| P09-Sqlite-3000-payload | 9.32 µs / 27,816 B | 14.40 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 10.27 µs / 27,816 B | 15.43 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 5.06 ns / 0 B | 3.63 ns / 0 B |

### .NET 11

#### Filter construction

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 24.09 ns / 64 B | 205.44 ns / 720 B | 341.40 ns / 1,128 B | — | 546.86 ns / 2,120 B | 379.17 ns / 1,120 B | 106.23 ns / 64 B |
| P02 | 161.10 ns / 376 B | 929.87 ns / 2,032 B | 2.79 µs / 5,376 B | 3.52 µs / 7,984 B | 4.35 µs / 9,368 B | — | — |
| P03 | 48.45 ns / 128 B | — | 693.60 ns / 2,376 B | — | 1.05 µs / 3,960 B | 5.08 µs / 11,272 B | — |

#### Specifications and expression trees

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 37.64 ns / 128 B | 323.75 ns / 1,048 B | 599.84 ns / 1,856 B | 788.05 ns / 2,632 B | 342.22 ns / 1,208 B | — |
| P05 | 61.18 ns / 248 B | 372.70 ns / 1,048 B | 739.41 ns / 1,856 B | 973.84 ns / 2,632 B | — | 1.32 µs / 2,760 B |

#### SQL generation and parameter binding

| Case | ZenPredicator 0.2.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 17.23 ns / 0 B | 2.19 ns / 0 B | — | 165.89 ns / 1,120 B | 529.76 ns / 1,648 B | 72.54 µs / 6,272 B | 3.67 µs / 13,364 B |
| P08 | 34.27 ns / 176 B | 22.16 ns / 176 B | 142.69 ns / 192 B | 189.03 ns / 344 B | 52.21 ns / 248 B | — | — |
| P10 | 368.80 ns / 192 B | 133.38 ns / 152 B | — | — | — | — | 48.66 µs / 41,954 B |
| P11-sql | 370.15 ns / 248 B | — | — | — | — | — | 13.01 µs / 16,457 B |

#### SELECT templates

| Case | ZenPredicator 0.2.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 25.69 ns / 160 B | 3.28 ns / 0 B | 177.03 ns / 1,160 B | 142.80 ns / 1,200 B | 138.52 ns / 1,232 B |

#### Query specification with paging

| Case | ZenPredicator 0.2.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 64.39 ns / 208 B | 800.27 ns / 1,680 B | 907.60 ns / 1,496 B | 126.16 ns / 720 B | 518.97 ns / 2,024 B |

#### Cached, uncached and generated plans

| Case | ZenPredicator 0.2.0 | ZenPredicator-new 0.2.0 | ZenPredicator-static 0.2.0 |
|---|---:|---:|---:|
| P05 | 61.18 ns / 248 B | 182.09 ns / 656 B | 105.93 ns / 440 B |
| P06 | 17.23 ns / 0 B | 138.14 ns / 360 B | — |
| P08 | 34.27 ns / 176 B | — | 29.80 ns / 176 B |
| P10 | 368.80 ns / 192 B | — | 37.60 ns / 40 B |

#### Generated fields and selector lambdas

| Case | ZenPredicator-generated 0.2.0 | ZenPredicator-lambda 0.2.0 | Hand |
|---|---:|---:|---:|
| P12 | 105.86 ns / 64 B | 1.10 µs / 1,296 B | 5.87 ns / 0 B |

#### Setup and changing inputs

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P05-input | 174.17 ns / 608 B | 323.81 ns / 1,048 B |
| P05-spec | 50.82 ns / 240 B | — |
| P07-compile | 14.71 ns / 96 B | — |
| P07-first | 32.77 ns / 288 B | — |
| P07-compiled | 5.09 ns / 0 B | — |
| P07-rotation | 24.73 ns / 216 B | — |
| P07-fixed | 3.36 ns / 0 B | 3.22 ns / 0 B |
| P08-rebind | 26.35 ns / 48 B | 11.57 ns / 48 B |
| P08-ref | 20.56 ns / 0 B | 10.95 ns / 0 B |
| P08-ref-rebind | 14.45 ns / 0 B | 6.81 ns / 0 B |
| P08-setup | 58.35 ns / 264 B | 28.61 ns / 176 B |
| P08-prepared | 13.71 ns / 0 B | 9.48 ns / 48 B |
| P08-prepared-both | 15.21 ns / 0 B | 9.72 ns / 48 B |
| P08-prepared-distinct | 16.10 ns / 48 B | 9.72 ns / 48 B |
| P08-prepared-text | 8.41 ns / 0 B | 4.81 ns / 0 B |
| P12-static | 8.90 ns / 0 B | 7.57 ns / 0 B |

#### Npgsql integer parameters

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 62.92 ns / 584 B | 42.26 ns / 496 B |
| P08-pg-typed-setup | 71.17 ns / 512 B | 67.07 ns / 464 B |
| P08-pg-object | 18.88 ns / 48 B | 15.51 ns / 48 B |
| P08-pg-typed | 15.55 ns / 0 B | 8.03 ns / 0 B |

#### PostgreSQL IN lists

| Case | ZenPredicator 0.2.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 21.18 ns / 0 B | 49.85 ns / 24 B | 2.00 µs / 9,977 B |
| P09-PostgreSql-5 | 87.59 ns / 112 B | 68.16 ns / 48 B | 9.84 µs / 14,825 B |
| P09-PostgreSql-100 | 60.11 ns / 488 B | 56.18 ns / 424 B | 25.12 µs / 68,670 B |
| P09-PostgreSql-3000 | 732.23 ns / 12,088 B | 491.37 ns / 12,024 B | 1.66 ms / 1,797,435 B |

#### Preparing and reading 3,000 values

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 666.64 ns / 12,024 B | 1.35 µs / 12,024 B |
| P09-PostgreSql-3000-prepare | 24.87 ns / 24 B | 9.44 ns / 56 B |
| P09-PostgreSql-3000-prepared | 12.95 ns / 0 B | 7.17 ns / 0 B |
| P09-SqlServer-3000-payload | 20.38 µs / 27,816 B | 24.98 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 26.45 µs / 27,816 B | 30.98 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 9.41 ns / 0 B | 7.82 ns / 0 B |
| P09-Sqlite-3000-payload | 27.29 µs / 27,816 B | 31.33 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 18.42 µs / 27,816 B | 21.03 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 17.52 ns / 0 B | 10.62 ns / 0 B |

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
CPU load and warmup order affect short operations. On .NET 10 the eight P08-prepared-distinct batches ranged from 15.44 to 16.19 ns. The median was 15.72 ns. P08-ref and P08-ref-rebind use one string and a reusable provider parameter.
The [allocation check](docs/benchmarks.md#interpret-the-samples) measured zero total bytes on each of 15 paths per runtime over 4,096 calls after 4,096 warmup calls.

P12-lambda builds two expression trees per call. Reuse generated fields to avoid building those selectors repeatedly.

#### What the reuse measurements include

P07-compile parses the template. P07-first includes parsing and the first render. P07-compiled reuses completed SQL.
P07-rotation cycles through 64 parameter prefixes in eight cache slots.
P08-pg compares object and typed Npgsql assignments. The setup rows include preparation and the first bind.
P08-setup returns the command. Retaining the binding for later calls can increase the initial allocation.
P09 includes the input snapshot and SQL lookup. The payload rows read ordinary parameter values. The prepare and prepared rows
measure preparing a result for reuse and reading its stored value, respectively.
