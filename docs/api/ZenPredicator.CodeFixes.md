# ZenPredicator.CodeFixes 0.2.0

C# reference for .NET 10 and .NET 11 projects. [Install ZenPredicator.CodeFixes and see the example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/packages/ZenPredicator.CodeFixes.md) · [Documentation index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/llms.txt)

## Resolve editor diagnostics in C# projects

Reference `ZenPredicator` for the source generator and analyzer. Reference `ZenPredicator.CodeFixes` with `PrivateAssets="all"` for Roslyn editor actions. This package has no runtime assembly.

- `ZPRD0003` offers **Bind SQL parameters** for interpolated comparisons such as `RawSql($"id = {id}")`. It emits `RawSql("id = {0}", id)`. Keep SQL syntax and identifiers under application control.
- `ZPRD0005` flags mixed AND and OR chains. The code fix uses explicit groups to preserve the original left-to-right interpretation. Review tenant constraints separately with `ScopedFilter<TEntity>`.
- `ZPRD0010` suggests a generated field for a direct selector with compatible null handling and a known consumer. It recognizes `ToExpression()`, `ToSql(dialect, OrderFields.CreateMap())` and explicit column registration in the model project. Keep selectors when relying on `UseSnakeCase()` or storing a filter for a later call.
- `ZPRD0011` requires correcting a generated predicate or SELECT declaration. Check the return type, matched members, operator inputs and paging keys. This diagnostic has no automatic code fix.
- `ZPRD0012` offers **Extract compiled predicate** at `ToSql` in an eligible SQL method. It extracts one or more fixed comparisons on distinct generated fields into a generated `[ZenPredicate]`. Reference `ZenPredicator.Sql`, set `dotnet_diagnostic.ZPRD0012.severity = suggestion` under `[*.cs]` in `.editorconfig` and apply the quick action. It is disabled by default.

[All diagnostic IDs](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/diagnostics.md) · [Static query declarations](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/generated-queries.md)
