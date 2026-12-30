# ZenPredicator.Abstractions 0.2.0

C# reference for .NET 10 and .NET 11 projects. [Install ZenPredicator.Abstractions and see the example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/packages/ZenPredicator.Abstractions.md) · [Documentation index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/llms.txt)

## Model a missing input, a NULL value or a reusable specification

- `Optional<T>.Unspecified` and `default(Optional<T>)` have `HasValue == false`. Reading `Value` then throws. Check `TryGetValue(out var value)`.
- `Optional<string?>.Specified(null)` has `HasValue == true`. With `EqualIfSpecified` it requests SQL IS NULL. Unspecified omits the condition. False and zero can be specified explicitly.
- `ISpecification<TEntity>.ToFilter()` returns `Filter<TEntity>`. Consumers can share a domain contract without a reference to a database driver.
- `[ZenEntity]` marks a model. `[ZenColumn("order_no")]` maps a property to a column. For an externally defined model use `[assembly: ZenEntity(typeof(Order))]` in the consuming assembly.

This package provides contracts. Install `ZenPredicator` in a project that invokes `Filter.For<T>()`, builds expressions or runs the bundled source generator. Add the SQL package for `[ZenQuery]` and `[ZenWhere]`.

[Optional values and scoped filters](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.2.0/docs/query-contract.md)
