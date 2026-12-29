# ZenPredicator.Dapper 0.1.0

C# reference for .NET 10 and .NET 11 projects. [Install ZenPredicator.Dapper and see the example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/docs/packages/ZenPredicator.Dapper.md) · [Documentation index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/llms.txt)

## Use a typed SQL predicate with Dapper

Import `Dapper` and `ZenPredicator`. This adapter includes the SQL package transitively. Supply an ADO.NET connection for your database.

- A reusable `SqlTemplate.Compile(template)` can render each predicate. Keep a `sql.PrepareSets()` result only as long as its input values should live. [Set reuse and supported drivers](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/docs/reusing-sql.md)
- `sql.ToDapperParameters()` returns `ZenDapperParameters` implementing `SqlMapper.IDynamicParameters`. Pass it as the parameter argument of `QueryAsync`. No intermediate `DynamicParameters` dictionary is required.
- A dynamic filter returns a condition. For an existing SELECT, append `sql.WhereClause` or insert `SqlTemplate.Apply` at a single `/*where*/` marker. For a mapped `QuerySpec<T>` pass `sql.Text` directly.
- `[ZenEntity]` generates `OrderFields`. For `filter.ToSql(SqlDialect.Sqlite)` use generated fields. For lambda selectors pass an explicit map, for example `OrderFields.CreateMap()`, as the next argument.
- For a generated query `OrderQueries.Search()`, use `GetSql(dialect)` with `new OrderQueries.SearchParameters(input, dialect)`. Use the same dialect on both calls.
- A reusable ADO.NET command can use `plan.Prepare(command, dialect)` and `binding.Bind(values)`. The application owns the connection, transaction and reader lifetime.

[Complete EF Core and Dapper example](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/samples/StandaloneEfAndDapper/Program.cs) · [Native AOT command factory](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/docs/compatibility.md)
