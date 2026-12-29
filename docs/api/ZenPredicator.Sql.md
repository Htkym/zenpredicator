# ZenPredicator.Sql 0.1.0

C# reference for .NET 10 and .NET 11 projects. [Install ZenPredicator.Sql and see the example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/docs/packages/ZenPredicator.Sql.md) · [Documentation index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/llms.txt)

## Generate parameterized SQL, a complete SELECT or a reusable command binding

- `filter.ToSql(SqlDialect.Sqlite, map)` returns a `SqlPredicateResult`. Its `Text` is the condition alone. `WhereClause` includes WHERE. `AndClause` adds a grouped AND. Supply generated field references or map every column used by a selector.
- `spec.ToSql(dialect, map)` returns a full SELECT. Register the table using `EntityMapBuilder<T>.Table`. `result.ApplyTo(command)` binds values. Set `CommandText` explicitly for a dynamic result.
- `[ZenPredicate]` generates a `CompiledPredicate<TEntity, TArgs>` for a WHERE condition. `[ZenQuery]` generates a `CompiledQuery<TEntity, TArgs>` for a SELECT. Use a parameterless static partial method. Named tuple elements or readable input properties match entity properties by name. Inputs include inherited properties from base classes and interfaces. The binder copies the value returned by a `ref` or `ref readonly` input getter. Duplicate declarations produce `ZPRD0011`.
- `[ZenPlan]` on `static void DefineFind(IQueryPlan<TEntity, TArgs> plan)` in a top-level static partial class matches input and entity properties by selector. Use `.Equal`, `.NotEqual` or `.Contains`. Call `Find()` for a fixed predicate. For optional inputs, keep at least one required condition, add `EqualIfSpecified`, `NotEqualIfSpecified` or `ContainsIfSpecified`, and call `Find(args, dialect)`. Use `Text` and `ApplyTo(command)` on that result. Clear parameters you own or use a fresh command when conditions change.
- `[ZenWhere]` supports `Equal`, `NotEqual`, `Contains`, `StartsWith`, `EndsWith`, `Between`, `In` and `NotIn`. Ranges take pairs. Sets take arrays. `[ZenOrderBy]` is required for generated paging.
- `plan.Prepare(command, SqlDialectKind.Sqlite)` reserves parameters. Call `binding.Bind(values)` before each execution. Only a complete generated query sets the command text. Keep a binding on one command and preserve parameter names, order and identity.
- `plan.PreparePair(command, dialect)` prepares a generated pair of integer arguments. Call `pair.Bind(tenant, id)`. Value copies share the command. For a typed Npgsql value binding on an eligible generated method, use `FindParameters.PrepareValue(command)`.
- `FindParameters.PrepareText(command, dialect)` binds one `string` equality or inequality without paging in a generated `Find` plan. Call `binding.Bind(values)` with that plan's argument type.
- `SqlTemplate.Compile(template).Apply(result)` renders one trusted `/*where*/` marker. Reuse the compiled template across requests. The eight slots contain SQL and plan metadata.
- `field.In(ids)` and `field.NotIn(ids)` return an `InPredicate<TEntity, TValue>`. Use `ToSql(dialect, map)` for a single predicate or `ToFilter()` for composition. Arrays, spans, enumerables and `FrozenValues<TValue>` snapshots are supported.
- `field.In(ids).PrepareWith(tenantField, dialect, map)` returns a `PreparedMembership<TScalar>`. Call `Bind(tenantId)` to add a required equality with a non-null value. It returns a `SqlPredicateResult` for that key.
- `result.PrepareSets()` keeps the current values for repeated PostgreSQL arrays, SQL Server OPENJSON or SQLite json_each. Rebuild when values change. A prepared PostgreSQL list can be an `IList<T>` with `IsReadOnly` set.
- `[ZenNpgsqlBinding]` on an eligible integer query named `Find` generates `FindParameters.Prepare(command)`. Call `Bind(args)` on the returned object. Other providers and unsupported arguments use the ordinary binding. See [usage and restrictions](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/docs/reusing-sql.md).

Use a trusted template for SQL syntax. Bind user values separately. Check SQLite decimal collation and Oracle named binding before deployment.

[Generated query example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/docs/generated-queries.md) · [Provider requirements](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/docs/query-contract.md)
