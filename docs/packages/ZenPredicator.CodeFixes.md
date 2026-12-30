# ZenPredicator.CodeFixes

Roslyn code fixes for ZenPredicator diagnostics ZPRD0003, ZPRD0005, ZPRD0010 and ZPRD0012. Bind raw SQL parameters, make AND/OR grouping explicit, switch to generated fields or extract a compiled predicate in C# editors.

Version 0.2.0 supports .NET 10 and .NET 11 projects. MIT license.

## Enable editor fixes

Add these references to the project containing your filters. Keep the development dependency private.

```xml
<ItemGroup>
  <PackageReference Include="ZenPredicator" Version="0.2.0" />
  <PackageReference Include="ZenPredicator.CodeFixes" Version="0.2.0" PrivateAssets="all" />
</ItemGroup>
```

The [core package](https://www.nuget.org/packages/ZenPredicator/0.2.0) supplies the analyzer and source generator. This package supplies editor actions for the diagnostics below.

| Diagnostic | Editor action |
|---|---|
| `ZPRD0003` | Choose **Bind SQL parameters** to replace a simple interpolation with numbered placeholders and separate values. |
| `ZPRD0005` | Group mixed AND and OR conditions while preserving the existing left-to-right logic. Check the grouping against the intended search. |
| `ZPRD0010` | Replace a direct selector with its generated field when the analyzer can verify the mapping and overload. A filter returned to its caller or passed to a custom SQL map keeps its selector. |
| `ZPRD0012` | Choose **Extract compiled predicate** at `ToSql` for one or more fixed conditions on distinct generated fields in a method that binds a command and returns SQL. Requires `ZenPredicator.Sql`. |

To enable `ZPRD0012`, reference `ZenPredicator.Sql` 0.2.0 and add this setting to `.editorconfig`.

```ini
[*.cs]
dotnet_diagnostic.ZPRD0012.severity = suggestion
```

Apply `[ZenEntity]` to the model or declare the type with an assembly attribute. Rebuild and inspect `obj/ZenPredicatorPlan.md` if generated fields do not appear. See the [diagnostic reference](https://github.com/Htkym/zenpredicator/blob/v0.2.0/docs/diagnostics.md) for ZPRD0001 through ZPRD0012.

## Documentation

[ZenPredicator.CodeFixes reference](https://github.com/Htkym/zenpredicator/blob/v0.2.0/docs/api/ZenPredicator.CodeFixes.md) · [API guide](https://github.com/Htkym/zenpredicator/blob/v0.2.0/docs/recipes.md) · [日本語](https://github.com/Htkym/zenpredicator/blob/v0.2.0/README.ja.md) · [AI index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/llms.txt) · [Issues](https://github.com/Htkym/zenpredicator/issues)
