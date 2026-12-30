# ZenPredicator diagnostics

The `ZenPredicator` package includes the C# generator and analyzer. Add `ZenPredicator.CodeFixes` with `PrivateAssets="all"` for editor fixes.

| ID | Default | Resolution |
| --- | --- | --- |
| ZPRD0001 | Error | Select a property or field path rooted at the lambda parameter. Move computations outside the selector. |
| ZPRD0002 | Error | Use `ToSql` for a predicate containing `RawSql`. Use typed conditions for EF Core. |
| ZPRD0003 | Error | Choose **Bind SQL parameters** for simple comparisons. For example, change `RawSql($"id = {id}")` to `RawSql("id = {0}", id)`. Review quoted, formatted or dynamic SQL manually. |
| ZPRD0004 | Warning, opt-in | Compile a `ScopedFilter<T>` with a mandatory condition when the optional filter could be empty. |
| ZPRD0005 | Warning | Specify how to group mixed AND and OR conditions. The editor fix preserves left association with `AndGroup` or `OrGroup`. |
| ZPRD0006 | Warning | Check the execution plan when using `TrimColumn` or `IgnoreCase`. PostgreSQL can use `ILIKE` for `IgnoreCase`. |
| ZPRD0007 | Warning | Pass a nonempty collection, or use an explicit constant predicate. Empty `In` matches none and empty `NotIn` matches all. |
| ZPRD0008 | Error | Choose a nonblank identifier without NUL that fits the target database limits. |
| ZPRD0009 | Error | Use an accessible, non-generic model. Declare `[ZenEntity]` types at the top level. |
| ZPRD0010 | Info | Use the [compatible generated field](#when-can-i-replace-a-selector-with-a-generated-field) for this selector. The editor fix updates named arguments. |
| ZPRD0011 | Error | Check the static predicate or SELECT signature, member types, operators, paging keys and selected dialects. |
| ZPRD0012 | Off | Choose **Extract compiled predicate** on a supported `ToSql` call to generate a reusable fixed plan. |

To enable the optional scope check and lower the severity of the index warning, add these entries to `.editorconfig`.

```ini
[*.cs]
dotnet_diagnostic.ZPRD0004.severity = warning
dotnet_diagnostic.ZPRD0006.severity = suggestion
```

The analyzer checks code it can resolve statically. Keep the runtime checks in the SQL compiler and expression compiler enabled. Pass trusted syntax to `RawSql`. For example, `filter.RawSql("amount > {0}", min)` binds `min` separately.

## Generated fields and maps

Apply `[ZenEntity]` to a model, or use `[assembly: ZenEntity(typeof(Invoice))]` for an external type. The generator emits `InvoiceFields` in the model namespace. It includes readable scalar properties, including inherited ones. It skips navigation properties, static members and indexers. If another accessible member hides a base property on the entity, the generator cannot map that base property. A filter input that needs the hidden property produces `ZPRD0011`.

When the project references `ZenPredicator.Sql`, `InvoiceFields.CreateMap()` produces an explicit column map. `[ZenColumn]` takes precedence over `[Column]`. Without either attribute, generation uses the property name. The portable mapping check includes PostgreSQL's 63-byte UTF-8 limit and SQL Server's 128-character limit.

A generated field normally has the same name as its property. If the name is the generated class name or conflicts with the SQL `CreateMap()` method, the generator appends underscores until it finds a free name. For example, use `RowFields.CreateMap__` for a property named `CreateMap` when `CreateMap_` is also a property. The column mapping and the C# selector still use the original property. `Instance` and `__Mapping` keep their property names.

## When can I replace a selector with a generated field?

`ZPRD0010` can replace `selector: x => x.TenantId` with `field: OrderFields.TenantId`.
The analyzer checks the field's origin, type, null handling and the overload selected after the edit.
It needs the generated field and its entity in the current project. It recognizes these uses.

- End a filter chain with `ToExpression()`.
- End a filter chain with `ToSql(dialect, OrderFields.CreateMap())`.
- Set the column name explicitly with `EntityMapBuilder<Order>.Column`.

A selector for `TenantId` can resolve to `tenant_id` through `UseSnakeCase()`.
A generated field carries its own column name, which may be `TenantId`. Keep the selector if you rely on a naming convention.
The editor skips filters stored for later use and SQL calls where it cannot verify the map.
See the [column mapping rules](query-contract.md) before switching a custom map to generated fields.

## Static predicates

`[ZenPredicate]` and `[ZenQuery]` match input members to entity properties by name. Conditions use AND and default to equality.
Use `[ZenWhere]` to change the comparison. Supply a named tuple or a type with readable properties. Inherited input properties count, including `ref` and `ref readonly` getters. An interface input includes inherited properties. If multiple interfaces declare `TenantId`, move it to one shared base interface or use a DTO with one `TenantId`.

```csharp
using ZenPredicator;

[ZenEntity]
public sealed record Invoice(int TenantId, [property: ZenColumn("order_no")] string? Number);

public static partial class InvoiceQueries
{
    [ZenPredicate(typeof(Invoice))]
    public static partial CompiledPredicate<Invoice, (int TenantId, string? Number)> ByNumber();
}
```

`InvoiceQueries.ByNumber()` returns a shared plan. Call `GetSql(dialect)`, `ApplyTo(command, dialect, values)`, or `ToExpression(values)` for each request. The expression snapshots the input values. With Dapper referenced, `new InvoiceQueries.ByNumberParameters(values, dialect)` implements `SqlMapper.IDynamicParameters`. Passing a struct to an `object` parameter can cause boxing.

Place `[ZenPredicate(typeof(Invoice))]` on a top-level static partial class to configure its static partial predicate declarations together. A method attribute overrides the class setting. Use `Dialects = SqlDialectFlags.SqlServer | SqlDialectFlags.PostgreSql` to restrict emitted templates. Requesting an omitted dialect throws `ZenPredicatorTranslationException`.

## When does Extract compiled predicate appear?

Install `ZenPredicator.Sql` and add `ZenPredicator.CodeFixes` with `PrivateAssets="all"`.
Turn on the suggestion in your project's `.editorconfig`.

```ini
[*.cs]
dotnet_diagnostic.ZPRD0012.severity = suggestion
```

Choose **Extract compiled predicate** in the editor's quick actions on `ToSql` to apply the change.

Use a non-generic static method returning `string` in a top-level, non-generic static class. Its body has three statements.
Store the result of `Filter.For<T>().Equal(...).ToSql(...)` in a local, call `ApplyTo(command)` on it and return its `Text`.
Chain one or more conditions on distinct generated fields from a local `[ZenEntity]`.
Use `Equal`, `NotEqual` or literal `Contains`, `StartsWith` and `EndsWith` with default options.
Supply a fixed built-in dialect. Pass the command as a parameter and read the values from parameters or their direct properties.
Omit the map or use the generated `CreateMap()` for the same entity.
The action adds a private `[ZenPredicate]` declaration. A single condition uses a private argument type. Multiple conditions use a named tuple.
Review the generated SQL before depending on exact text or parameter counts. A fixed plan can bind a NULL where a dynamic filter emits `IS NULL`.

Keep dynamic filters for conditional branches, custom mappings and other input shapes. The editor omits the suggestion
if it cannot establish that the rewrite preserves the query, or if the replacement would remove comments.

## Fix ZPRD0011 in a generated query

- Use `CompiledPredicate<TEntity, TArgs>` with `[ZenPredicate]` or `CompiledQuery<TEntity, TArgs>` with `[ZenQuery]`. Declare only one of these attributes on the method and give it a unique name without overloads.
- Check the argument name and type for each `ZenWhere`. Use an array for `In` or `NotIn`, a pair of bounds for `Between` and a string for literal matching.
- Select distinct readable properties. For paging, provide `ZenOrderBy` and distinct `int` argument names for `Skip` and `Take`.
- Exclude SQLite for comparisons that require a different storage representation, such as `DateTimeOffset` ranges.

For `[ZenPlan]`, declare one `static void DefineName(IQueryPlan<TEntity, TArgs> plan)` in a top-level static partial class. Use a single method chain and two direct property selectors per condition. Use non-nullable entity and argument types. Reserve the generated method name and derived names such as `NameParameters` and `NamePredicate`. For example, `DefineSearch` and `DefineSearchParameters` can generate members with the same name. Use `Filter.For` for runtime branching.

See [the full declaration and provider requirements](generated-queries.md).

## Build plan

A project with ZenPredicator declarations writes `ZenPredicatorPlan.md` in each target framework’s intermediate directory. The first framework also writes the shared copy at `obj/ZenPredicatorPlan.md` by default. It lists field mappings, SQL templates, parameter slots and NULL comparisons. Set `<ZenPredicatorEmitPlan>false</ZenPredicatorEmitPlan>` in the project to disable the file. The property controls plan output independently of field generation.
