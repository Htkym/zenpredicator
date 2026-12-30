# Choosing a query path

Use the [comparison tables for .NET 10](../README.md#net-10) and [.NET 11](../README.md#net-11) to compare the work your application needs.

| Use case | Start with | Compare |
|---|---|---|
| Users choose fields and filters | [Dynamic filters with a separate tenant scope](recipes.md#how-do-i-keep-tenant-restrictions-when-the-search-is-empty) | P02 and P05-input for construction, P06 for a cached SQL predicate |
| One SELECT with different optional conditions | [Compile the trusted template once](reusing-sql.md) | P07-first for initial use, P07-compiled for a hit, P07-rotation for more shapes than cache entries |
| Fields, operators and ordering known at build time | [Generate a predicate or SELECT](generated-queries.md) | P10-static includes pattern escaping. P07-fixed and P12-static return fixed SQL only. |
| Repeated command with changing values | [Prepare and reuse its binding](generated-queries.md) | Include P08-setup once for each command. Use the prepared row that matches how often values change. |
| New PostgreSQL integer keys on each call | [Opt into typed Npgsql parameters](reusing-sql.md#how-does-zennpgsqlbinding-avoid-boxing) | Compare P08-pg-object with P08-pg-typed, including setup for one-off calls. |
| Repeated use of a large IN list | [Keep the prepared result with the data](reusing-sql.md) | Compare P09 payload with one prepare plus repeated reads. Binding the value and executing the command add separate costs. |

## Interpret the samples

The tables show mean elapsed time and allocated bytes per operation from eight rounds.
The runner warms each steady method for at least 500 ms, alternates execution order and validates each batch outside the timer.
The results apply to the [machine and runtime versions listed with the tables](../README.md#benchmark-results).
BenchmarkDotNet 0.16.0-preview.2 measures steady operations separately with three warmup iterations, three measured iterations and a 150 ms target per iteration. Cold starts use eight fresh processes. Tiny differences, especially for constant lookups, can fall within run-to-run variation.
Database execution depends on the provider, query plan, data and transport.

Bytes per operation measure allocations on the calling thread, rounded to the nearest byte.
A displayed 0 B can hide a fractional average. A separate check measures total bytes over 4,096 calls after 4,096 warmup calls. A generated expression serves as a positive allocation control.
It covers P06, P07-fixed, P07-compiled, P08-ref, P08-ref-rebind, P08-prepared, P08-prepared-both,
P08-prepared-text, P08-pg-typed, P12-static, three prepared PostgreSQL payload reads (5, 100 and 3,000 items)
and two prepared JSON reads (SQL Server and SQLite with 3,000 items).

With an object-valued ADO.NET parameter, each command slot can reuse one previous boxed integer in addition to the current value.
Alternating two warmed pairs can therefore allocate 0 B. P08-prepared-distinct shows the cost of boxing new keys.
P08-setup prepares a binding, calls `Bind` once and returns the command. Keeping the binding for later calls can require
more memory if the JIT would otherwise remove a temporary allocation. Use the prepared rows for subsequent calls.
Creating strings and executing a query can allocate even when a repeated bind allocates nothing.

The P08 setup and prepared rows use `Prepare`. When setup dominates, measure the corresponding value-type API with your
own command lifetime. Use [PreparePair](reusing-sql.md#when-can-i-use-preparepair) for two required integer keys,
[PrepareText](reusing-sql.md#when-can-i-use-preparetext) for one string equality or inequality, or
[PrepareValue](reusing-sql.md#how-does-zennpgsqlbinding-avoid-boxing) for a supported typed Npgsql plan.
Include the cost of storing a new binding in a field if your application does so.

## Workloads

The fixtures use tenant-scoped orders with nullable priority and notes containing LIKE metacharacters.
The handwritten controls use fixed SQL where indicated. A builder that emits a full SELECT performs more work than one returning a predicate.

| Case | Timed operation | Comparison boundary |
|---|---|---|
| P01 | Build one tenant equality | Includes a field-name AST from DataFilters. Its output contract differs from the typed selectors. |
| P02 | Build tenant AND (status 1 OR 3) AND amount ≥ 20 AND amount < 80 | Five leaves. Logical grouping affects the expected IDs. |
| P03 | Evaluate ten search fields | Only tenant and status have values. |
| P04 | Invoke a reusable two-condition specification with changing values | Includes materializing the predicate or specification. |
| P05 | Produce an expression tree | ZenPredicator uses prepared filters with or without a cached plan. Gridify uses a parsed tree and a prepared mapper. P05-parse isolates parsing. |
| P05-spec | Bind fresh arguments to a generated SELECT and call `ToQuerySpec` | Includes the filter and selected fields. SQL generation and EF execution are outside the timer. |
| P05-input | Construct the two-field input and return an expression | Includes fresh filter construction. Standard P05 reuses a bound filter. The `ZenPredicator-static` row binds new arguments and returns a fresh expression. |
| P06 | Render a SQL predicate or statement | ZenPredicator, Vali-Flow, Dommel and SqlKata receive prepared input. SqlKata emits a full SELECT. Hand uses a fixed clause. |
| P07 | Produce SELECT text and parameter information | ZenPredicator inserts a prepared predicate at a checked placeholder. Hand has constant SQL. |
| P07-compile, P07-first | Compile the marker or compile and render once | The predicate is ready before timing. First use includes initial template storage and rendering. |
| P07-compiled, P07-rotation | Reuse a compiled template | One hot plan or 64 prebuilt plans with different parameter prefixes rotating through eight slots. The rotation includes misses and replacement, without assuming every access misses. |
| P07-fixed | Look up a complete SQLite SELECT string | A generated ZenQuery template and its handwritten constant. Parameters are verified outside the timer. |
| P08 | Bind two integers to a real SQLite command | Reuses parameter sources. Clears the collection before binding. Validation executes the command outside the timer. |
| P08-rebind | Assign two integers using the existing command | The tenant changes and status stays constant. Includes matching the existing parameter layout and boxing. |
| P08-setup | Create two parameters, set the command text and bind the first input | Starts from an existing cleared command. Includes the prepared binding object. |
| P08-prepared | Rebind the tenant and a fixed status | The generated plan checks the parameter count, names, order and object identities. The direct control writes through retained parameter references. |
| P08-prepared-both | Alternate two integer pairs | Both values change on each call. |
| P08-prepared-distinct | Bind a sequence of new keys | Increment a 16-bit counter and bind its value and negation. Both paths include counter arithmetic. |
| P08-prepared-text | Rebind one prepared text argument | Alternate two strings. Provider parameter creation is outside the timer. |
| P08-ref, P08-ref-rebind | Apply or rebind one string | A SQLite command subclass supplies the same preallocated parameter for fresh bindings. |
| P08-pg-object, P08-pg-typed | Change two integer keys on an existing Npgsql command | Cycle through 65,536 pairs. The handwritten controls assign Value or TypedValue directly through the same parameter references. The generated bindings also validate the command. |
| P08-pg-object-setup, P08-pg-typed-setup | Set up a PostgreSQL command and bind its first pair | Clear an existing command, set its text, create parameters and set the two keys. Database I/O is outside these four tests. |
| P09 | Render an IN filter for 0, 5, 100 or 3,000 IDs | SQL Server uses OPENJSON above 2,000. PostgreSQL uses ANY. The SQLite comparison sets its parameter budget to 999 and uses json_each above that limit. |
| P09 payload | Materialize deferred JSON or array values | Times conversion from a prepared plan. SqlKata expands lists during SQL compilation. |
| P09 prepare, prepared | Prepare a payload or read a saved one | Both start with owned snapshots. Hand wraps a PostgreSQL array in a read-only collection or serializes JSON and reads the saved value directly. ZenPredicator reads through the returned parameter collection. |
| P10 | Compensate nullable inequality and escape a literal LIKE search | The standard path builds a filter and retrieves values. The static path retrieves SQL and constructs a typed binder that already holds the escaped string. Hand builds an escaped string using Replace. SqlKata uses explicit compensation and a raw clause with a bound pattern. |
| P11 | Build a tenant filter ordered by ID, skipping eight and taking eight | Specification construction only. P11-sql also compiles a full SQLite SELECT. |
| P12 | Build and render two equalities from generated fields or selector lambdas | P12-static retrieves a fixed SQLite string. P08 and P15 exercise its generated binder. |

The P09 hand implementation builds expanded placeholders and copies the input. For array and JSON strategies it returns fixed SQL and a snapshot.
The P09 filter reads an integer span and calls `Filter.For<Order>().In(OrderFields.Id, ids.AsSpan()).ToSql(dialect, map)`.
For a standalone condition, `OrderFields.Id.In(ids).ToSql(dialect, map)` skips the intermediate filter.
For a deferred LINQ sequence, include enumeration in the first measurement. If the input stays fixed across requests
that share the same access rights, [keep the snapshot or prepare it with a required key](reusing-sql.md#how-do-i-avoid-copying-the-same-in-list).
SqlKata renders a full SELECT with one parameter per ID. The runner omits its 3,000-ID SQL Server case because that exceeds 2,100 parameters.
SQLite uses its native execution limit for the expanded competitor. Only ZenPredicator and the hand SQL use the 999-parameter policy.

## Package versions

The tables identify the package versions used with ZenPredicator 0.2.0. The LINQKit comparison uses `LinqKit.Core`.
FlexQuery.NET uses its Dapper package. Linq.PredicateBuilder 1.1.0 ships its DLL with JIT optimization disabled.
Treat that result as specific to this distribution. Dapper.AOT provides execution interceptors and has no predicate builder.

| Package | Version |
|---|---|
| [Vali-Flow.Core](https://www.nuget.org/packages/Vali-Flow.Core/2.0.3) | 2.0.3 |
| [Vali-Flow.Sql](https://www.nuget.org/packages/Vali-Flow.Sql/1.2.0) | 1.2.0 |
| [FlexQuery.NET.Dapper](https://www.nuget.org/packages/FlexQuery.NET.Dapper/4.0.0) | 4.0.0 |
| [DataFilters](https://www.nuget.org/packages/DataFilters/0.13.2) | 0.13.2 |
| [Ardalis.Specification](https://www.nuget.org/packages/Ardalis.Specification/10.0.0) | 10.0.0 |
| [LinqBuilder](https://www.nuget.org/packages/LinqBuilder/4.1.0) | 4.1.0 |
| [LinqKit.Core](https://www.nuget.org/packages/LinqKit.Core/1.3.2) | 1.3.2 |
| [Linq.PredicateBuilder](https://www.nuget.org/packages/Linq.PredicateBuilder/1.1.0) | 1.1.0 |
| [Gridify](https://www.nuget.org/packages/Gridify/2.20.0) | 2.20.0 |
| [Dapper.SqlBuilder](https://www.nuget.org/packages/Dapper.SqlBuilder/2.1.100) | 2.1.100 |
| [SqlKata](https://www.nuget.org/packages/SqlKata/4.0.1) | 4.0.1 |
| [InterpolatedSql](https://www.nuget.org/packages/InterpolatedSql/3.0.0) | 3.0.0 |
| [Dapper.SimpleSqlBuilder](https://www.nuget.org/packages/Dapper.SimpleSqlBuilder/5.0.3) | 5.0.3 |
| [Dommel](https://www.nuget.org/packages/Dommel/3.5.3) | 3.5.3 |
| [Dapper](https://www.nuget.org/packages/Dapper/2.1.100) | 2.1.100 |
| [Dapper.AOT](https://www.nuget.org/packages/Dapper.AOT/1.1.0) | 1.1.0 |
| [BenchmarkDotNet](https://www.nuget.org/packages/BenchmarkDotNet/0.16.0-preview.2) | 0.16.0-preview.2 |
| EF Core | 10.0.16 and 11.0.1 |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.3 and 11.0.0 |
