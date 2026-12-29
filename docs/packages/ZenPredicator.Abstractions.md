# ZenPredicator.Abstractions

Share `Optional<T>`, `ISpecification<T>`, typed fields, immutable filter snapshots and mapping attributes between .NET projects without database dependencies.

Version 0.1.0 supports .NET 10 and .NET 11 projects. MIT license.

```sh
dotnet add package ZenPredicator.Abstractions --version 0.1.0
```

## Distinguish an omitted field from an explicit NULL

```csharp
using ZenPredicator;

var omit = Optional<string?>.Unspecified;
var matchNull = Optional<string?>.Specified(null);
Console.WriteLine(omit.HasValue);
Console.WriteLine(matchNull.TryGetValue(out var value) && value is null);
```

This prints `False` and `True`. Read `Value` only when `HasValue` is true, or use `TryGetValue`.

## Decide where to reference the core

A domain assembly can implement `ISpecification<TEntity>` and expose `Filter<TEntity> ToFilter()` using these contracts. For the fluent builder, LINQ conversion, source generator and analyzer, install [ZenPredicator](https://www.nuget.org/packages/ZenPredicator/0.1.0). A consumer can generate fields for an external model with `[assembly: ZenEntity(typeof(Order))]`.

See the [filter and NULL contracts](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/query-contract.md).

## Documentation

[ZenPredicator.Abstractions reference](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/api/ZenPredicator.Abstractions.md) · [API guide](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/recipes.md) · [日本語](https://github.com/Htkym/zenpredicator/blob/v0.1.0/README.ja.md) · [AI index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/llms.txt) · [Issues](https://github.com/Htkym/zenpredicator/issues)
