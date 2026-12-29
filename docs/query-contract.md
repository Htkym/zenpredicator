# Predicate and query contracts

## Composition

`Filter.For<T>()` represents an absent condition. Both `And` and `Or` remove empty operands.
Negating an empty filter leaves it empty. `Filter.True<T>()` and `Filter.False<T>()` are explicit constants.
Conversion throws for an empty filter unless you choose `EmptyFilterBehavior.MatchAll` or `MatchNone`.
For a standalone SQL predicate, `MatchAll` omits the WHERE clause. For a SELECT it emits a true condition.

A chain combines conditions from left to right. `a.Or(b).And(c)` means `(a OR b) AND c`.
Group alternatives with `AndGroup` or `OrGroup`. The conditional variants skip their callback when the flag is false.
`&`, `|` and `!` correspond to `And`, `Or` and `Not`.

Pass mandatory and optional conditions separately to `ScopedFilter<T>.Create`.
`WithOptional` replaces only the optional group and `AndMandatory` adds a restriction.
Keep the scope until translation. Calling `Build()` deliberately returns an ordinary, freely composable filter.
The caller must supply a real authorization predicate. A tautology cannot enforce tenant isolation.

| Input | Result |
|---|---|
| `Equal(x => x.Note, null)` or `Optional<string?>.Specified(null)` with `EqualIfSpecified` | IS NULL |
| `Optional<T>.Unspecified` or an absent nullable value with `EqualIfSpecified` | Omit the condition |
| Empty string, zero or false | Compare the supplied value |
| `StringPresencePolicy.IgnoreEmpty` or `IgnoreWhiteSpace` | Also omit empty or whitespace input as requested |
| Null collection with `InIfSpecified` or `NotInIfSpecified` | Omit the condition |
| Null array or sequence passed to `In` or `NotIn` | Throws `ArgumentNullException`. For an optional collection, use `InIfSpecified` or `NotInIfSpecified`. |
| Empty collection | IN is false and NOT IN is true |
| `BetweenIfSpecified` with a missing endpoint | Omit the range. Use a one-sided comparison for an open range. |
| Reversed bounds | False by default. Choose `InvalidRangeBehavior.Throw` to reject the range. |

Check a nullable array before calling `AsSpan()`. An empty span cannot distinguish a missing array from one with zero elements.
To match null as a member, supply an element with a null value, for example `new int?[] { null, 3 }`.

Selectors must be member paths rooted at the entity. Values and collection membership belong to each filter snapshot.
For a `byte[]` field, dynamic `Equal`, `NotEqual`, `In` and `NotIn` compare byte content.
An empty buffer is a value and matches another empty buffer. It is distinct from null.
The filter copies the input bytes, including each buffer in a `byte[][]`. A later write to the source does not change the condition.
Use the dynamic filter API for binary columns. Generated static predicates do not accept array-valued columns.
Supply immutable custom scalar values and stateless converters.
An expression plan shares the entity parameter and immutable member accesses. Repeated scalar translations of one filter
can reuse its bound operands. A new filter owns its own values. For two to eight compatible scalar slots, values of
the same type share a typed holder. Different types retain individual holders. Mutable arrays are snapshotted.
`ToExpression` still constructs a fresh lambda on this path. Shared SQL plans never hold the current request's values.

[Generated predicates and SELECT queries](generated-queries.md) use fixed templates with separate parameter bindings.
The generated expression factory copies arguments into a value frame before constructing the expression.

## Mapping and binding

Use an explicit, generated or EF-derived map. Register the table before compiling a full SELECT.
An explicit column overrides an existing mapping. EF maps reject references to ignored properties.
Use the generated descriptor, `CreateMap()` or a registered column to apply a `[Column]` or `[ZenColumn]` name.
`UseSnakeCase()` applies to unmapped paths without a column name. A generated field already has a name, even when it matches the C# property. For example, `x => x.TenantId` can resolve to `tenant_id` while `OrderFields.TenantId` resolves to `TenantId`. Register the column explicitly if both forms must use `tenant_id`.
`RequireMappedColumns()` rejects all unresolved paths, including generated names.

```csharp
var map = new EntityMapBuilder<Order>()
    .Table("Orders", "dbo")
    .Column(x => x.Id, "Id")
    .Column(x => x.TenantId, "TenantId")
    .Column(x => x.Number, "order_no", isAnsi: true, size: 64)
    .Build();

var options = new SqlCompileOptions { TableAlias = "o", ParameterPrefix = "@search", StartIndex = 2 };
var result = scoped.ToSql(SqlDialect.SqlServer, map, options);
command.CommandText = SqlTemplate.Apply("SELECT o.Id FROM dbo.Orders o /*where*/", result);
result.ApplyTo(command);
```

Pass a trusted template with exactly one marker. The helper wraps the predicate as one logical group.
If the same statement recurs, use `SqlTemplate.Compile(template)` and pass each new result to the returned object's `Apply` method.
The eight slots are shared safely and store only completed SQL and eligible immutable plans.
Template conflict detection is conservative. It also checks `?zp0`, `@'zp0'`, `:zp0` and `$zp0` against `@zp0`.
Names are compared in full, so `@zp1` and `?zp10` are distinct. PostgreSQL casts such as `id::int4` do not
reserve a parameter called `int4`. The [Npgsql parser](https://github.com/npgsql/npgsql/blob/v11.0.0/src/Npgsql/SqlQueryParser.cs)
also distinguishes double colons from named parameters. A parameter-like token in a SQL comment or literal may also conflict. Use a different `ParameterPrefix` if needed. A different plan requires a fresh name check.
For an existing WHERE clause, append `AndClause` after grouping your original conditions.
`Prepare` and `ApplyTo` check for name collisions before adding parameters. The checks include the driver's own aliases, such as `?zp1` and `@zp1` with MySqlConnector. Use `Rebind` only on a command with the same SQL, parameter names and provider types.
Dynamic `Rebind` resolves all destination parameters before writing, including commands whose parameters are out of order.
This check covers missing targets. Value converters and driver setters can still fail during the write. Discard the command if that happens.
Dapper accepts `result.ToDapperParameters()`. The provider creates the command parameters.
For a generated plan, call `Prepare(command, dialect)` once, then `Bind(values)` before each execution.
A binding validates the command layout and can reuse the current and previous boxed integer per parameter.
Changing to a new integer can still require boxing. Keep the binding on its original command and avoid concurrent use.
If generated argument access can invoke application code, the binder checks the layout after reading the arguments.
Custom binding delegates can call `PreparedParameters.CheckLayout()` after reading input properties and before writing values.
Keep getters and converters independent of the command. Never mutate its parameters during binding.

To reuse the same set of values, keep the result of `PrepareSets()` with the owning request. It can retain a read-only PostgreSQL
list or the serialized input for SQL Server OPENJSON or SQLite json_each. Ordinary arrays still get defensive copies.
[SQL reuse and typed Npgsql binding](reusing-sql.md) describes input ownership, eligible types and fallback behavior.
SQLite `json_each` receives unsigned 32-bit integers as nonnegative JSON numbers, including `4294967295`.

ADO.NET's object-valued setters can box scalar values. SQL Server string sizes are 4,000 for Unicode and 8,000 for ANSI, or -1 above the threshold.

`RawSql("priority > {0}", minimum)` is for developer-controlled syntax. The numbered placeholders become bound parameters.
Never pass user-supplied SQL, identifiers, sort directions or templates. The analyzer rejects direct interpolation.
EF translation rejects raw SQL, including inside groups. Raw fragments bypass the shared plan cache.

## Provider semantics

`ClrCompatible` compensates nullable inequality, negation and membership. A null in a set becomes an explicit null test.
`Relational` disables automatic CLR compensation. Explicit null checks and explicit null membership retain their meaning.
Use the same mode on both sides when comparing results.
Default string matching follows the database. The EF adapter uses escaped LIKE to match the SQL compiler.
Use `Apply(filter, dialect)` on a composed query where the provider cannot be inferred.
The core `ToExpression()` uses .NET string methods. `Like` requires the EF adapter or an explicit hook.
Only `Like` treats the pattern as a wildcard expression. `TrimColumn` and case conversion can prevent index seeks.

| Dialect | Collection strategy | Notes |
|---|---|---|
| SQL Server | Expand up to the statement budget of 2,000, then OPENJSON | Set the actual compatibility level. OPENJSON needs 130 or later. Level 160 enables IS DISTINCT FROM. |
| PostgreSQL | Bind one typed array with ANY or ALL | Names have a 63-byte limit. IgnoreCase uses ILIKE. Check the restrictions on nondeterministic ICU collations. |
| SQLite | Expand up to 32,766 or opt into 999, then json_each | LIKE folds ASCII case by default. The library leaves connection pragmas alone. |
| MySQL and MariaDB | Expand | Identifiers use backticks. The LIKE escape character is `!`. |
| Oracle | Expand | Parameters use `:zp0`. Enable [OracleCommand.BindByName](https://docs.oracle.com/en/database/oracle/oracle-database/26/odpnt/CommandBindByName.html) for repeated names. Oracle treats empty strings as NULL. |

The parameter budget includes paging slots. Account for parameters in surrounding SQL by lowering `ParameterLimit`.
Set `InStrategy` to require a specific strategy. Unsupported combinations throw.
For PostgreSQL converted arrays, use provider values matching supported element types.
For SQL Server JSON, specify the provider type and precision for converted or fixed-scale columns.

The table describes dynamic filters. [Fixed templates](generated-queries.md#provider-requirements-for-fixed-templates) keep a stable parameter count by using arrays or JSON for sets.

Microsoft.Data.Sqlite [stores decimal values as text](https://learn.microsoft.com/dotnet/standard/data/sqlite/types).
Range comparisons use `ef_compare` and ordering uses `COLLATE EF_DECIMAL`. A connection opened by the
[EF Core SQLite provider](https://learn.microsoft.com/ef/core/providers/sqlite/limitations) supplies both.
For an independent SQLite connection, register them before querying decimal columns.
Use a sortable value converter for SQLite comparisons or ordering on `DateTimeOffset`, `TimeSpan` or `ulong`.
For a generated query, map the sortable representation to a separate property or exclude SQLite.

```csharp
connection.CreateFunction<decimal?, decimal?, int?>("ef_compare",
    static (a, b) => a.HasValue && b.HasValue ? decimal.Compare(a.Value, b.Value) : null,
    isDeterministic: true);
connection.CreateCollation("EF_DECIMAL", static (left, right) =>
    decimal.Compare(decimal.Parse(left, System.Globalization.CultureInfo.InvariantCulture),
        decimal.Parse(right, System.Globalization.CultureInfo.InvariantCulture)));
```

For a SQL Server table type such as `dbo.OrderIds ([Id] int NOT NULL)`, configure the provider parameter in your application.

```csharp
var options = new SqlCompileOptions
{
    InStrategy = InExpansionStrategy.TableValuedParameter,
    TableParameter = new("Id", static p =>
    {
        var parameter = (Microsoft.Data.SqlClient.SqlParameter)p;
        parameter.SqlDbType = System.Data.SqlDbType.Structured;
        parameter.TypeName = "dbo.OrderIds";
    })
};
```

## Related rows, paging and projection

Register the relationship and both key columns for a correlated collection predicate.
`Any` uses EXISTS. `All` checks for the absence of a failing row, so an empty collection satisfies it.

```csharp
var lines = db.Model.CreateEntityMap<OrderLine>();
var orders = db.Model.CreateEntityMap<Order>(
    b => b.Collection(o => o.Lines, o => o.Id, l => l.OrderId, lines));
var eligible = Filter.For<Order>().Any(o => o.Lines, Filter.For<OrderLine>().GreaterThan(l => l.Units, 1));
var scoped = ScopedFilter<Order>.Create(tenant, eligible);
var next = new QuerySpec<Order>(scoped)
    .SeekAfter(OrderFields.Amount, lastAmount, OrderFields.Id, lastId, nulls: NullSortOrder.NullsLast)
    .Page(take: 25);
var command = next.SelectFields(OrderFields.Id).ToSql(SqlDialect.PostgreSql, orders);
```

Use a unique non-null cursor key. The two-field overload sorts both keys in the same direction.
Specify the NULL placement for a nullable first key. Use a provider-translatable comparison type.
`ForCount()` removes sorting, projection and offset paging. A cursor condition remains part of the filter.
Use the original scoped filter to count all rows before the cursor restriction.

For offset paging, call `OrderByField` repeatedly before `Page`. Add a unique tie-breaker for deterministic pages.
SQL Server requires ordering for paging. Its explicit NULL sorting uses CASE expressions.
PostgreSQL and SQLite support native NULL ordering, with different defaults.

Use `ApplyProjection` for the ordered array of selected fields in EF. For a typed destination, apply the unprojected query first,
then use a typed LINQ selector.

## Cache ownership

Each structural key includes the entity, tree, dialect, compatibility, mapping revision, parameter layout and query shape.
Structural equality checks the nodes after hashing. The SQL cache and the separate cache of AND, OR, NOT and group nodes each retain at most 2,048 entries across two generations.
Each field can also reuse its comparisons, default string matches and the last single-slot and expanded membership shapes.
Setting a different `CacheCapacity` gives the options instance a separate bounded cache. Reuse the same map and options.
A cached plan contains SQL text, parameter metadata and structural fields. Values, converter closures and commands stay with each call.
Reuse generated fields on the hot path. For diagnostics or a fresh translation, set `UseCache = false`.

[Run a SQLite query with EF Core and Dapper](getting-started.md) · [Reuse a template, an IN list or a command](reusing-sql.md)
