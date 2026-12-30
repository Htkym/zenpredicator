# Reuse SQL text, IN values and Npgsql parameters

ZenPredicator 0.2.0 · .NET 10 and .NET 11 · namespace `ZenPredicator`

| What changes between calls? | What to keep | What to do for each call |
|---|---|---|
| The values in a dynamic predicate | `SqlTemplate.Compile(template)` and the entity map | Build the predicate, call `template.Apply(result)`, then bind the current parameters. |
| A large IN list changes infrequently | The result of `sql.PrepareSets()`, scoped to the owner of those values | Call `ApplyTo` for new parameters or `Rebind` on an existing command. Build a new result when the list changes. |
| Several predicates share a list | `FrozenValues.Create(ids)` | Pass the snapshot to `In` or `NotIn` for each field. |
| The list stays fixed and a required key changes | `OrderFields.Id.In(ids).PrepareWith(OrderFields.TenantId, dialect, map)` | Call `Bind(tenantId)` and apply the new result. |
| A fixed SELECT receives different arguments | A generated `[ZenQuery]` plan and one binding per command | Call `binding.Bind(args)` before each execution. |
| A PostgreSQL lookup receives new integer keys | A binding created by `[ZenNpgsqlBinding]` | Use `Queries.FindParameters.Prepare(command)` once, then call `Bind` for each pair. |

## Run the example without a server

Use a console project with `ZenPredicator.Sql` 0.2.0. The core dependency includes the C# source generator.
Add `Npgsql` 10.0.3 for .NET 10 or 11.0.0 for .NET 11. The example uses disconnected commands.
It prints `True 11`, `29` and `11 8`. The snapshot keeps the first ID even after the original array changes.
The last command reuses that snapshot and changes the tenant parameter.

```csharp
using Npgsql;
using ZenPredicator;

var template = SqlTemplate.Compile(
    """SELECT "Id" FROM "Orders" /*where*/ ORDER BY "Id" """);
var ids = new[] { 11, 17, 29 };
var snapshot = FrozenValues.Create(ids);
var filter = Filter.For<Order>()
    .Equal(OrderFields.TenantId, 7)
    .In(OrderFields.Id, snapshot);
var sql = filter.ToSql(SqlDialect.PostgreSql, OrderFields.CreateMap()).PrepareSets();
ids[0] = 99;

using var search = new NpgsqlCommand(template.Apply(sql));
sql.ApplyTo(search);
var payload = (IList<int>)search.Parameters[1].Value!;
Console.WriteLine($"{payload.IsReadOnly} {payload[0]}");

using var lookup = new NpgsqlCommand();
var binding = Queries.FindParameters.PrepareValue(lookup);
binding.Bind((7, 11));
binding.Bind((8, 29));
Console.WriteLine(((NpgsqlParameter<int>)lookup.Parameters[1]).TypedValue);

var byIds = OrderFields.Id.In(snapshot)
    .PrepareWith(OrderFields.TenantId, SqlDialect.PostgreSql, OrderFields.CreateMap());
var first = byIds.Bind(7);
using var command = new NpgsqlCommand(template.Apply(first));
first.ApplyTo(command);
byIds.Bind(8).Rebind(command);
Console.WriteLine($"{((IList<int>)command.Parameters[0].Value!)[0]} {command.Parameters[1].Value}");

[ZenEntity]
public sealed record Order(int TenantId, int Id);

public static partial class Queries
{
    [ZenNpgsqlBinding]
    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id))]
    public static partial CompiledQuery<Order, (int TenantId, int Id)> Find();
}
```

To execute a command, give it an open connection to a database containing the quoted table and columns in the example.
`Prepare` here reserves client-side parameters. The driver's own `NpgsqlCommand.Prepare()` is a separate operation.

## How does SqlTemplate.Compile handle a different WHERE clause?

Supply trusted SQL with exactly one `/*where*/` marker. `Apply` surrounds a nonempty predicate with parentheses and removes
the marker for an empty predicate. The remaining SQL must be valid in either case. Use `ScopedFilter<T>` to keep required
tenant conditions when optional filters are absent. Keep input values in parameters.

A compiled template has eight cache slots. Each slot holds a translated plan and completed SQL text.
The key is the exact immutable plan, including its parameter names. Different providers, aliases or expanded list lengths
can produce different plans. Collisions replace a slot and may require another render. A cache miss checks the names again.
The template can be shared by concurrent callers. It holds no commands, value bags or converter closures.
For a single call, use `SqlTemplate.Apply(template, result)`. For a fixed statement, use a generated query.

## How do I avoid copying the same IN list?

For one SQL predicate, `OrderFields.Id.In(ids).ToSql(dialect, map)` takes a snapshot and translates it directly.
Call `ToFilter()` on the membership predicate to combine it with other filters or build a LINQ expression.
`NotIn` supports the same operations. The [empty-list and NULL rules](query-contract.md) apply in both cases.

- Create a new snapshot whenever the source list changes.
  `FrozenValues.Create(ids)` enumerates its input once. Pass that snapshot to different fields of the same value type
  or use `Filter.For<Order>().In(OrderFields.Id, snapshot)`. `Count` includes duplicates and nulls. `NullCount` counts null entries.
  Snapshots support value types without managed references, strings and byte arrays. Each byte array is copied.
  For other element types use the regular collection overloads.
- Prefer the array or span overload if the data is already contiguous. Arbitrary iterators and composed LINQ sequences
  can take longer to snapshot because the library enumerates them without giving the source access to its storage.
  With a repeated list, pay that cost once in `FrozenValues.Create` and store the snapshot with its owner.
- If the set, dialect and mapping stay fixed, keep the SQL result and call `PrepareSets()` once.
  For a single, nonempty set without a converter, you can store `var parameter = prepared.Parameters[0]` outside the loop
  when the result has one read-only list or JSON parameter. Empty or all-NULL lists can produce no parameters.
  Check the actual result. A normal array implements `IList<T>` too. Reuse only the prepared representation,
  such as a `ReadOnlyCollection<int>` or a JSON `string`. Re-read the value when the result or a converter changes.
- If just one required equality changes, use `PrepareWith` as above. It adds an AND condition to the set, including
  when the set is empty. Supply the authenticated tenant ID to `Bind`. Null keys are rejected.
  The result of each bind is independent. The fixed plan can be shared by requests authorized for the **same** set
  when the mapping and converters are thread-safe. Use a separate command per concurrent operation.
  Create a new plan for another list, provider, mapping, alias or parameter limit.

## When does SqlPredicateResult.PrepareSets save a copy?

The regular `In` and `NotIn` methods snapshot their inputs. The normal PostgreSQL parameter exposes an independent array.
The opt-in result keeps a read-only view for supported PostgreSQL arrays or a serialized string for SQL Server
`OPENJSON` and SQLite `json_each`. Preparation can move serialization errors to the call to `PrepareSets()`.

- PostgreSQL callers using the prepared representation must accept an `IList<T>` with `IsReadOnly` set.
  Keep the normal result when the application or driver needs a concrete array. The real driver checks used Npgsql
  10.0.3 and 11.0.0 with `int` and `int?`. See [Npgsql write mappings](https://www.npgsql.org/doc/types/basic.html)
  and the list converters in [10.0.3](https://github.com/npgsql/npgsql/blob/v10.0.3/src/Npgsql/Internal/TypeInfoMapping.cs)
  and [11.0.0](https://github.com/npgsql/npgsql/blob/v11.0.0/src/Npgsql/Internal/TypeInfoMapping.cs).
- Scalar expansion, table-valued parameters, column converters and unsupported array elements keep their existing binding behavior.
  PostgreSQL byte, enum and nested binary arrays use the normal conversion or copy path. NULL membership and empty lists
  retain the [query semantics](query-contract.md).
- Keep prepared results with the request or data set they represent. Their lifetime includes the stored values.
  Shared SQL shape caches contain no prepared values. Commands and their parameter collections belong to one caller.

## When can I use PreparePair?

For a generated predicate or SELECT with exactly two non-nullable integer arguments in a tuple, call
`var pair = Queries.Find().PreparePair(command, SqlDialectKind.Sqlite)` and then `pair.Bind(tenantId, id)`.
A complete query supplies the command text. A predicate only binds the parameters.

The compact path needs an empty command and two integer comparisons in input order on SQLite, PostgreSQL or SQL Server.
It keeps one prior box per slot. Copies of the binding refer to the same parameters and update history.
It uses the driver's `Value` property. A new integer can still require boxing. Other supported plans and commands with existing parameters use the regular
binding. The parameter order, names and identity must stay unchanged. Leave driver metadata alone and keep each
command local to a single sequential operation.

## When can I use PrepareText?

For one `string` equality or inequality without paging, the generator adds `FindParameters.PrepareText(command, dialect)`
to a method named `Find`. Pass the original input object to `Bind` before each execution. Empty commands can use
one compact slot. Commands that already contain parameters use the regular binding. The same command ownership and
layout rules apply to both. Use `Prepare` for a pattern such as `Contains`.

## How does ZenNpgsqlBinding avoid boxing?

Apply `[ZenNpgsqlBinding]` to a partial `[ZenQuery]` or `[ZenPredicate]` method.
When Npgsql is available to the consuming compilation and all conditions use non-nullable `int` arguments with
`Equal` or `NotEqual`, the generator can use [`NpgsqlParameter<int>.TypedValue`](https://www.npgsql.org/doc/basic-usage.html#strongly-typed-parameters).
Integer offset and limit arguments are supported. Only a generated query sets the command text.

The typed path requires an empty Npgsql command and the PostgreSQL dialect. It validates parameter count, order, identity, names,
`DbType`, `NpgsqlDbType` and `DataTypeName` before writing. Keep the binding with that command. A binding handles external
value changes by writing the current arguments again. Do not share it between threads, commands or connections.

The example calls `Queries.FindParameters.PrepareValue(lookup)` once and calls `Bind` twice on the same local variable.
This saves one allocation when preparing a supported integer lookup. Copies refer to the same command.
If you frequently copy the binding between variables or replace a field, prefer the class returned by
`Queries.FindParameters.Prepare(lookup)`. Both accept the same arguments. Keep one binding per command.

`Bind` updates parameter values and leaves `CommandText` unchanged. Use a new command and binding when you change the statement.

Pass the dialect as the second argument for a different provider. Other command types, existing parameters,
unsupported argument types or a missing Npgsql assembly select the regular binder. Nullable integers, strings,
enums and decimals retain their normal conversions. The underlying packages have no Npgsql runtime dependency.

[Generated query contracts](generated-queries.md) · [Benchmarks and setup costs](benchmarks.md) · [Package guide](recipes.md)
