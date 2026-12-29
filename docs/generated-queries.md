# Generate SQL and bind typed parameters in C#

ZenPredicator 0.1.0 supports `net10.0` and `net11.0`. Install `ZenPredicator.Sql` for ADO.NET. `ZenPredicator.Dapper` and `ZenPredicator.EntityFrameworkCore` include SQL transitively. The generator ships with `ZenPredicator`. All examples use the `ZenPredicator` namespace.

Use this feature for a query whose fields and operators are known at build time. Use [ZenPlan](#define-a-fluent-plan-with-zenplan) to map input names to entity properties and keep a required key alongside optional conditions. For arbitrary groups, joins, converters or a variable sort, use the [fluent API](recipes.md). The [SQLite sample](../samples/StandaloneEfAndDapper/Program.cs) executes both approaches.

## Generate a WHERE condition or a SELECT statement

```csharp
using ZenPredicator;

public sealed record Order(int Id, int TenantId, [property: ZenColumn("order_no")] string Number, int? Quantity);

public static partial class OrderQueries
{
    [ZenPredicate(typeof(Order))]
    [ZenWhere(nameof(Order.Quantity), ZenOperator.NotEqual)]
    public static partial CompiledPredicate<Order, (int TenantId, int? Quantity)> Excluding();

    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id), Skip = "Offset", Take = "Limit")]
    [ZenWhere(nameof(Order.Number), ZenOperator.Contains)]
    [ZenOrderBy(nameof(Order.Id))]
    public static partial CompiledQuery<Order, (int TenantId, string Number, int Offset, int Limit)> Search();
}
```

`OrderQueries.Excluding()` generates just the condition. `OrderQueries.Search()` generates a complete statement. For SQLite, the second template is

```sql
SELECT "Id" FROM "Orders" WHERE "TenantId" = @zp0 AND "order_no" LIKE @zp1 ESCAPE '\' ORDER BY "Id" ASC LIMIT @zp3 OFFSET @zp2
```

With `(7, "A-10%", 0, 10)`, the value of `@zp1` is `%A-10\%%`. The input percent sign is literal. The outer percent signs implement substring matching.

- Put a parameterless static partial method in a top-level, non-generic static partial class. Use a named tuple or a type with readable properties for the arguments.
- Input properties inherited from a base class participate in the filter. Each `ref` or `ref readonly` input property is read by value. The mapped entity property must be readable by an expression tree.
- The generator reads inherited instance properties through the type that declares them. A static member with the same name cannot replace the tenant value or a paging key.
- An interface argument includes readable properties declared by its base interfaces. If two interfaces declare the same property name, use a single shared declaration or a DTO. The generator reports `ZPRD0011` for a duplicate.
- Match input names to entity properties. All conditions use AND. Include the tenant property explicitly and supply its trusted value.
- Select entity property names with `nameof`. The generator uses `[ZenColumn]`, then `[Column]`, then the property name. Set `Schema` separately from the table. EF mapping configuration and value converters are only available to dynamic maps.
- Use one `[ZenOrderBy]` per key, in priority order. For example, `[ZenOrderBy(nameof(Order.Quantity), SortDirection.Descending, NullSortOrder.NullsLast)]`. Finish with a unique key.
- `Skip` and `Take` name distinct nonnegative `int` arguments. Paging requires an ordering. A limit of zero returns no rows. Paging values follow all predicate values in the parameter list.
- Restrict generation with `Dialects = SqlDialectFlags.Sqlite | SqlDialectFlags.PostgreSql`. Requesting a dialect omitted at build time throws `ZenPredicatorTranslationException`.

## Choose the argument type for ZenWhere

| `ZenOperator` | Example argument member | Meaning |
|---|---|---|
| `Equal` | `int TenantId` | Default comparison when no attribute is present. |
| `NotEqual` | `int? Quantity` | NULL-safe inequality, including a NULL argument. |
| `Contains`, `StartsWith`, `EndsWith` | `string Number` | Literal text. NULL input throws. Use the fluent `Like` for wildcard syntax. |
| `Between` | `(int From, int To) Quantity` | Inclusive range with non-null bounds of the underlying type. A reversed range matches no rows. |
| `In`, `NotIn` | `int?[] Quantity` | Array elements match the property type. A NULL element tests NULL explicitly. An empty set matches none for `In` and all for `NotIn`. |

For example, `[ZenWhere(nameof(Order.Quantity), ZenOperator.In)]` can take `(int TenantId, int?[] Quantity)` as the plan input. Bind `(7, [null, 2, 5])` to include missing quantities. A null array is invalid.
Generated sets support `byte`, `short`, `int`, `long`, enums backed by those types and strings. Generated ranges support those integer types, `decimal`, `DateTime`, `DateOnly`, `TimeOnly` and, outside SQLite, `DateTimeOffset`.

## Prepare a command once and bind new values

With an open ADO.NET connection and the `OrderQueries` class above, use

```csharp
var plan = OrderQueries.Search();
using var command = connection.CreateCommand();
var binding = plan.Prepare(command, SqlDialectKind.Sqlite);
binding.Bind((7, "A-10%", 0, 10));
var first = command.ExecuteScalar();
binding.Bind((8, "B", 0, 10));
var second = command.ExecuteScalar();
```

`CompiledQuery.Prepare` sets `CommandText` and creates the parameter objects. `CompiledPredicate.Prepare` creates parameters for a condition, so the caller must provide the surrounding statement. Both return a `PreparedBinding<TArgs>`. The provider's own `DbCommand.Prepare()` is a separate operation.

Call `Bind` before each execution. Close any active reader before reusing the command. Share the generated plan across requests, and keep each command and binding local to one sequential operation. Changing parameter count, order, names or objects invalidates the binding. Recreate it with a fresh command. The application owns disposal and transactions.

For one execution, `plan.ApplyTo(command, dialect, values)` adds the parameters. A complete query sets the command text. A predicate leaves it unchanged. Existing parameter names must not conflict with generated names. Oracle callers must enable `BindByName`.

For two required integer keys, [PreparePair](reusing-sql.md#when-can-i-use-preparepair) supports `Bind(first, second)` or `Bind((first, second))` on a value-type binding.

## Use typed Npgsql parameters for integer keys

Add `[ZenNpgsqlBinding]` to a `[ZenPredicate]` or `[ZenQuery]` declaration. For a method named `Find`,
call `Queries.FindParameters.Prepare(command)` to opt in. Calling `Queries.Find().Prepare(command, dialect)` still uses the standard binding.
The typed path needs an empty Npgsql command, the PostgreSQL dialect, and non-nullable integer arguments
for equalities, inequalities and optional paging. It writes `NpgsqlParameter<int>.TypedValue` after checking
the entire binding. The generated helper uses the ordinary binding for other supported inputs and providers.
See [the runnable example and fallback rules](reusing-sql.md).

## Use Dapper or EF Core

With Dapper referenced, the generator emits a nested `SearchParameters` struct. With EF Core, use `ApplyProjection` to honor the selected columns.

```csharp
var input = (TenantId: 7, Number: "A-10%", Offset: 0, Limit: 10);
var query = OrderQueries.Search();
var dialect = SqlDialectKind.Sqlite;
var ids = await connection.QueryAsync<int>(query.GetSql(dialect),
    new OrderQueries.SearchParameters(input, dialect));
var rows = await db.Orders.ApplyProjection(query.ToQuerySpec(input)).ToArrayAsync();
var condition = OrderQueries.Excluding().ToExpression((7, null));
var eligible = await db.Orders.Where(condition).ToArrayAsync();
```

Import `Dapper` and `Microsoft.EntityFrameworkCore`. Ensure EF maps `Number` to `order_no` too, using `[Column]` or model configuration. The selected fields come back from `ApplyProjection` as an object array in projection order. Database string collation controls matches. The ordinary LINQ expression uses .NET string operations.

## Provider requirements for fixed templates

| Provider | Generated collection and ordering behavior |
|---|---|
| SQL Server | `OPENJSON` requires compatibility level 130 or higher. Set explicit NULL ordering with `ZenOrderBy`. |
| PostgreSQL | `ANY` or `ALL` receives a typed array. |
| SQLite | `json_each` reads the array. Decimal ranges need `ef_compare` and decimal ordering needs `EF_DECIMAL`. See [SQLite connection setup](query-contract.md#provider-semantics). |
| MySQL and MariaDB | `JSON_TABLE` reads the array. Each string is limited to 4,000 UTF-16 code units. |
| Oracle | Enable `OracleCommand.BindByName` for repeated parameters. `JSON_TABLE` text elements must be nonempty and fit 4,000 UTF-8 bytes. |

Inspect `obj/ZenPredicatorPlan.md` for the SQL per dialect and the input member behind each slot. See [ZPRD0011](diagnostics.md#static-predicates) if the declaration is rejected. The [performance guide](benchmarks.md) separates template lookup, parameter preparation, repeated binding and database execution.

## Define a Fluent plan with ZenPlan

Use `[ZenPlan]` on a static method named `DefineName` in a top-level static partial class.
Write one chain on the `IQueryPlan<TEntity, TArgs>` parameter. Each pair of selectors reads an entity property and
an input property. Their names can differ. Use non-nullable types for `TEntity` and `TArgs`. Their properties can be nullable.
The generator reads the declaration at build time. Call the generated `Name` method. The application never needs to call `DefineName`.

Use `Equal`, `NotEqual` and `Contains` for required conditions. If every condition is required, `Queries.Name()`
returns a compiled predicate like `[ZenPredicate]`. Keep an existing attribute-based declaration if the argument
names and condition order already fit. The extra selectors require more work during compilation and use the same
binding logic at run time.

For optional conditions, pass the arguments and dialect to
`Queries.Name(args, dialect)` and use `Text` and `ApplyTo` on the result.

### Keep a required tenant and add optional conditions

Install `ZenPredicator.Sql` 0.1.0 and `Microsoft.Data.Sqlite` 10.0.16 or 11.0.1 for your target framework.
This standalone example prints `1`. It skips the status check and searches for a literal percent sign within tenant 7.

```csharp
using Microsoft.Data.Sqlite;
using ZenPredicator;

using var db = new SqliteConnection("Data Source=:memory:");
db.Open();
using var command = db.CreateCommand();
var search = Queries.Find(new Search(7, null, "50%"), SqlDialect.Sqlite);
command.CommandText = """
    WITH Orders(Id, TenantId, Status, Note) AS
        (VALUES (1, 7, 1, '50% off'), (2, 8, 1, '50% off'), (3, 7, 2, '500'))
    SELECT Id FROM Orders WHERE
    """ + " " + search.Text;
search.ApplyTo(command);
Console.WriteLine(command.ExecuteScalar());

[ZenEntity]
public sealed record Order(int Id, int TenantId, int Status, string? Note);

public readonly record struct Search(int Tenant, int? State, string? Keyword);

public static partial class Queries
{
    [ZenPlan(Dialects = SqlDialectFlags.Sqlite)]
    public static void DefineFind(IQueryPlan<Order, Search> plan) =>
        plan.Equal(row => row.TenantId, args => args.Tenant)
            .EqualIfSpecified(row => row.Status, args => args.State)
            .ContainsIfSpecified(row => row.Note, args => args.Keyword);
}
```

- For an optional plan, put `[ZenEntity]` on a top-level entity in the same project. Keep at least one required condition. Take the tenant ID from your authenticated context.
- `EqualIfSpecified`, `NotEqualIfSpecified` and `ContainsIfSpecified` omit null inputs. An empty string still requests a search.
- The generator can select among up to eight combinations of three optional conditions on integer keys and text searches.
  Other valid definitions use the dynamic filter implementation when necessary. Use `var` for the result.
- Use a fresh command or clear parameters you own before switching shapes. The precomputed forms reserve parameter names
  for the entire set of conditions, even when some are absent. Existing parameters outside that range can stay.
  For joins, grouped conditions, custom converters or computed inputs, start with [Filter.For](recipes.md).
