# ZenPredicator.Dapper

Use ZenPredicator filters and generated queries with Dapper. Bind SQL parameters through `SqlMapper.IDynamicParameters` or reuse ADO.NET commands with Prepare and Bind.

Version 0.1.0 supports .NET 10 and .NET 11 projects. MIT license.

```sh
dotnet add package ZenPredicator.Dapper --version 0.1.0
```

## Pass a typed filter to Dapper

This example accepts an open SQLite connection with an `Orders` table. Reference your database driver in the application.

```csharp
using System.Data;
using Dapper;
using ZenPredicator;

[ZenEntity]
public sealed record Order(int Id, int TenantId, string Number);

public static class Queries
{
    public static Task<IEnumerable<int>> Find(IDbConnection connection, int tenantId, string term)
    {
        var filter = Filter.For<Order>().Equal(OrderFields.TenantId, tenantId)
            .Contains(OrderFields.Number, term);
        var sql = filter.ToSql(SqlDialect.Sqlite);
        return connection.QueryAsync<int>("SELECT Id FROM Orders " + sql.WhereClause,
            sql.ToDapperParameters());
    }
}
```

`[ZenEntity]` generates the field descriptors and their column names. When using lambda selectors for SQL, pass an explicit map to `ToSql`.
`WhereClause` includes WHERE. `Text` on a predicate contains only the condition. Use `QuerySpec<T>` with a mapped table or `[ZenQuery]` for a full statement. Never interpolate a search term into SQL.

For a fixed query named `Search`, the generator also emits `SearchParameters`. See the [SQLite sample](https://github.com/Htkym/zenpredicator/blob/v0.1.0/samples/StandaloneEfAndDapper/Program.cs) and [prepared binding guide](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/generated-queries.md). Native AOT users should use the [typed Dapper.AOT command factory](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/compatibility.md#use-dapperaot-with-sqlite).

## Documentation

[ZenPredicator.Dapper reference](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/api/ZenPredicator.Dapper.md) · [API guide](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/recipes.md) · [日本語](https://github.com/Htkym/zenpredicator/blob/v0.1.0/README.ja.md) · [AI index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/llms.txt) · [Issues](https://github.com/Htkym/zenpredicator/issues)
