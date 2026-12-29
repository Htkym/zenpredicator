# ZenPredicator.EntityFrameworkCore

Apply shared predicates, projections and keyset pagination to IQueryable with EF Core 10 or 11. Reuse relational column names and value converters when generating SQL for Dapper or ADO.NET.

Version 0.1.0 supports .NET 10 and .NET 11 projects. MIT license.

```sh
dotnet add package ZenPredicator.EntityFrameworkCore --version 0.1.0
```

## Apply a filter to a DbSet

Use a relational EF Core provider matching your runtime. The following method takes a configured DbContext.

```csharp
using Microsoft.EntityFrameworkCore;
using ZenPredicator;

public sealed record Order(int Id, int TenantId, string Number);

public static class Search
{
    public static Task<int[]> Ids(DbContext db, int tenantId, string term)
    {
        var filter = Filter.For<Order>().Equal(x => x.TenantId, tenantId)
            .Contains(x => x.Number, term);
        var page = new QuerySpec<Order>(filter).OrderByField(x => x.Id).Page(take: 10);
        return db.Set<Order>().Apply(page).Select(row => row.Id).ToArrayAsync();
    }
}
```

`Apply` returns an `IQueryable<T>`. Use `ApplyProjection` for a spec with `SelectFields`, including one from `CompiledQuery.ToQuerySpec`. Keep the expression tree intact for server translation.

## Use the same mapping with Dapper

Create `db.Model.CreateEntityMap<Order>()` once per EF model and pass it to `ToSql`. Add [ZenPredicator.Dapper](https://www.nuget.org/packages/ZenPredicator.Dapper/0.1.0) for `ToDapperParameters`. The [SQLite sample](https://github.com/Htkym/zenpredicator/blob/v0.1.0/samples/StandaloneEfAndDapper/Program.cs) verifies both results and shows column mapping. See [provider semantics](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/query-contract.md#provider-semantics) for collation and decimal handling.

## Documentation

[ZenPredicator.EntityFrameworkCore reference](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/api/ZenPredicator.EntityFrameworkCore.md) · [API guide](https://github.com/Htkym/zenpredicator/blob/v0.1.0/docs/recipes.md) · [日本語](https://github.com/Htkym/zenpredicator/blob/v0.1.0/README.ja.md) · [AI index](https://raw.githubusercontent.com/Htkym/zenpredicator/v0.1.0/llms.txt) · [Issues](https://github.com/Htkym/zenpredicator/issues)
