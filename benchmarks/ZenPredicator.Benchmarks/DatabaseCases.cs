using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Vali_Flow.Sql.Extensions;
using ZenPredicator.IntegrationTests;
using static ZenPredicator.Benchmarks.Workload;
using Flow = Vali_Flow.Sql.Dialects;

namespace ZenPredicator.Benchmarks;

internal static class DatabaseCases
{
    private sealed class OrdersContext(DbContextOptions<OrdersContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.Entity<Order>().ToTable("Orders").Property(row => row.Id).ValueGeneratedNever();
        }
    }

    public static async Task<int> RunAsync(bool containers, bool measure)
    {
        int visited = await RunProviderAsync(SqlDialect.Sqlite, new Flow.SqliteDialect(),
            new DbContextOptionsBuilder<OrdersContext>().UseSqlite("Data Source=:memory:").Options, measure).ConfigureAwait(false);
        if (!containers) return visited;

        await using (var postgres = DatabaseServers.PostgreSql())
        {
            await postgres.StartAsync().ConfigureAwait(false);
            visited += await RunProviderAsync(SqlDialect.PostgreSql, new Flow.PostgreSqlDialect(),
                new DbContextOptionsBuilder<OrdersContext>().UseNpgsql(postgres.GetConnectionString()).Options, measure).ConfigureAwait(false);
        }
        await using (var sql = DatabaseServers.SqlServer())
        {
            await sql.StartAsync().ConfigureAwait(false);
            var connection = new SqlConnectionStringBuilder(sql.GetConnectionString()) { InitialCatalog = "Bench" };
            visited += await RunProviderAsync(SqlDialect.SqlServer, new Flow.SqlServerDialect(),
                new DbContextOptionsBuilder<OrdersContext>().UseSqlServer(connection.ConnectionString).Options, measure).ConfigureAwait(false);
        }
        return visited;
    }

    private static async Task<int> RunProviderAsync(SqlDialect dialect, Flow.ISqlDialect flowDialect,
        DbContextOptions<OrdersContext> options, bool measure)
    {
        await using var db = new OrdersContext(options);
        if (dialect.Kind == SqlDialectKind.Sqlite)
            await db.Database.OpenConnectionAsync().ConfigureAwait(false);
        await db.Database.EnsureCreatedAsync().ConfigureAwait(false);
        if (dialect.Kind != SqlDialectKind.Sqlite)
            await db.Database.OpenConnectionAsync().ConfigureAwait(false);
        db.Set<Order>().AddRange(Data.Rows);
        await db.SaveChangesAsync().ConfigureAwait(false);
        db.ChangeTracker.Clear();

        var connection = db.Database.GetDbConnection();
        var scenario = $"P15-{dialect.Kind}";
        Console.Error.WriteLine($"{scenario} server={connection.ServerVersion}");
        string id = dialect.QuoteIdentifier(nameof(Order.Id));
        string select = $"SELECT {id} FROM {dialect.QuoteIdentifier("Orders")} WHERE ";
        string order = " ORDER BY " + id;
        string sql = select + dialect.QuoteIdentifier(nameof(Order.TenantId)) + " = @tenant AND "
            + dialect.QuoteIdentifier(nameof(Order.Status)) + " = @status" + order;
        var map = OrderFields.CreateMap();
        string generated = select + OrderQueries.ByTenantAndStatus().GetSql(dialect.Kind) + order;
        var source = db.Set<Order>().AsNoTracking();
        var expected = new[] { Data.Matches(Data.Pair, 1).ToArray(), Data.Matches(Data.Pair, 2).ToArray() };
        void Check(int tenant, List<int> ids) => Data.Ensure(ids.SequenceEqual(expected[tenant - 1]));

        Workload[] group =
        [
            Create(scenario, "Hand-EF", tenant =>
            {
                int status = Data.Status;
                return source.Where(row => row.TenantId == tenant && row.Status == status).OrderBy(row => row.Id).Select(row => row.Id).ToList();
            }, Check),
            Create(scenario, "ZenPredicator-EF", tenant => source.Where(PredicateCases.FilterPair(tenant).ToExpression())
                .OrderBy(row => row.Id).Select(row => row.Id).ToList(), Check),
            Create(scenario, "ZenPredicator-static-EF", tenant => source.Where(OrderQueries.ByTenantAndStatus().ToExpression((tenant, Data.Status)))
                .OrderBy(row => row.Id).Select(row => row.Id).ToList(), Check),
            Create(scenario, "Hand-Dapper", tenant => connection.Query<int>(sql, new { tenant, status = Data.Status }).AsList(), Check),
            Create(scenario, "ZenPredicator-Dapper", tenant =>
            {
                var result = PredicateCases.FilterPair(tenant).ToSql(dialect, map);
                return connection.Query<int>(select + result.Text + order, result.ToDapperParameters()).AsList();
            }, Check),
            Create(scenario, "ZenPredicator-static-Dapper", tenant => connection.Query<int>(generated,
                new OrderQueries.ByTenantAndStatusParameters((tenant, Data.Status), dialect.Kind)).AsList(), Check),
            Create(scenario, "Vali-Flow.Sql", tenant =>
            {
                var result = SqlCases.Flow(tenant).ToSql(flowDialect);
                return connection.Query<int>(select + result.Sql + order, result.Parameters).AsList();
            }, Check)
        ];
        return Program.CheckAndRun(group, measure, database: true);
    }
}
