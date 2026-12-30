# Database and runtime compatibility

ZenPredicator 0.2.0 targets .NET 10 and .NET 11. Use the EF Core major version that matches your target.
The source generator, analyzer and editor fixes run in the compiler or IDE. The application supplies the database
driver, connection and transaction.

## Choose a provider

| Provider | Use with ZenPredicator | Check before deploying |
|---|---|---|
| SQLite 3.54.0 | EF Core, Dapper and ADO.NET | Check column storage and collation. Numeric ordering can differ from text ordering. Use a parameter budget that matches the SQLite build. |
| PostgreSQL 17.12 | EF Core, Dapper and ADO.NET | Use the PostgreSQL dialect. Bind arrays with a compatible driver. See [Npgsql typed binding](reusing-sql.md#how-does-zennpgsqlbinding-avoid-boxing). |
| SQL Server 2022 | EF Core, Dapper and ADO.NET | Set the database compatibility level. Levels 150 and 160 use different SQL for some nullable comparisons. Large lists may use OPENJSON. |
| MySQL 8.4.13 and MariaDB 11.8.10 | SQL and Dapper with MySqlConnector 3.1.0 | Select the matching dialect. Keep the provider's parameter aliases distinct. |
| Oracle Free 23.26.4 | SQL and Dapper with Oracle.ManagedDataAccess.Core 23.26.401 | Enable named binding. An empty string is NULL in Oracle. |

The integration suite checks SQLite, PostgreSQL and SQL Server. MySQL, MariaDB and Oracle have narrower coverage
for paging, generated queries, literal matching and null handling. Check EF Core translations separately on those engines.
For array limits, NULL semantics, wildcard escaping and case sensitivity, see [provider semantics](query-contract.md#provider-semantics).

## Native AOT

Use a generated plan with ADO.NET when the query shape is fixed. For Dapper, use a typed Dapper.AOT command factory.
The SQLite paths cover Windows and Linux x64. Regular Dapper dynamic execution can raise trimming or AOT warnings.
EF Core has [restrictions on precompiling dynamically composed queries](https://learn.microsoft.com/ef/core/performance/nativeaot-and-precompiled-queries).

For PostgreSQL, [`ZenNpgsqlBinding`](reusing-sql.md#how-does-zennpgsqlbinding-avoid-boxing) can use
`NpgsqlParameter<int>` when the driver is available at compile time. Use a driver configuration
[compatible with Native AOT](https://www.npgsql.org/doc/release-notes/8.0.html).
Support for this integer path does not imply support for all driver features or user-defined mappings.

Publish and exercise the queries your application actually uses on its target OS and architecture.
Install the [native build prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/) for the chosen runtime identifier.

## Use Dapper.AOT with SQLite

In an empty .NET 10 console project, install these packages. Use Microsoft.Data.Sqlite 11.0.1 for .NET 11.

```sh
dotnet add package ZenPredicator.Dapper --version 0.2.0
dotnet add package Dapper.AOT --version 1.1.0
dotnet add package Microsoft.Data.Sqlite --version 10.0.16
```

Replace `Program.cs` with this example. The command factory passes the SQL parameters to Dapper.AOT.
The mandatory tenant filter selects two rows even though the table contains three.

```csharp
using System;
using Dapper;
using Microsoft.Data.Sqlite;
using ZenPredicator;

using var connection = new SqliteConnection("Data Source=:memory:");
connection.Open();
using var setup = connection.CreateCommand();
setup.CommandText = """
    CREATE TABLE Orders(Id INTEGER, TenantId INTEGER);
    INSERT INTO Orders VALUES (1, 7), (2, 8), (3, 7);
    """;
setup.ExecuteNonQuery();

var filter = Filter.For<Order>().Equal(OrderFields.TenantId, 7);
var sql = filter.ToSql(SqlDialect.Sqlite);
var count = connection.Command("SELECT COUNT(*) FROM Orders " + sql.WhereClause,
    handler: new OrderParameters()).ExecuteScalar<long>(sql.ToDapperParameters());
Console.WriteLine(count);

[ZenEntity]
internal sealed record Order(int Id, int TenantId);

internal sealed class OrderParameters : CommandFactory<ZenDapperParameters>
{
    public override void AddParameters(in UnifiedCommand command, ZenDapperParameters args) =>
        args.AddParameters(command.Command!, null);
}
```

Run `dotnet run -c Release`. The expected output is `2`.
To generate a native executable, set `<PublishAot>true</PublishAot>` in the project and run
`dotnet publish -c Release -r linux-x64` on Linux x64 or use `-r win-x64` on Windows x64.

[Install and run a query](getting-started.md) · [Generated queries](generated-queries.md) · [SQL and command reuse](reusing-sql.md)
