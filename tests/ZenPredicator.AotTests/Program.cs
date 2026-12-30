using Microsoft.Data.Sqlite;
#if !Ado
using Dapper;
#endif
#if !Ado && !Dapper
using ZenPredicator;
#endif

using var connection = new SqliteConnection("Data Source=:memory:");
connection.Open();
using var setup = connection.CreateCommand();
setup.CommandText = """
    CREATE TABLE orders(id INTEGER, tenant INTEGER, status INTEGER);
    INSERT INTO orders VALUES (1, 7, 1), (2, 8, 1), (3, 7, 1), (4, 7, 0);
    """;
setup.ExecuteNonQuery();
const string select = "SELECT sum(id) FROM orders WHERE ";
using var command = connection.CreateCommand();
#if Ado || Dapper
command.CommandText = select + "\"tenant\" = @zp0 AND \"status\" = @zp1";
command.Parameters.AddWithValue("@zp0", 7);
command.Parameters.AddWithValue("@zp1", 1);
#else
var plan = Queries.ForTenant();
command.CommandText = select + plan.GetSql(SqlDialectKind.Sqlite);
plan.ApplyTo(command, SqlDialectKind.Sqlite, (7, 1));
#endif
long sum = (long)command.ExecuteScalar()!;
#if Dapper
sum += connection.Command(command.CommandText, handler: new HandParameters()).ExecuteScalar<long>((7, 1));
#elif Ado
sum += (long)command.ExecuteScalar()!;
#else
var predicate = Filter.For<Order>().Equal(OrderFields.Tenant, 7).Equal(OrderFields.Status, 1);
var map = OrderFields.CreateMap();
var result = predicate.ToSql(SqlDialect.Sqlite, map);
if (command.CommandText != select + result.Text) throw new InvalidOperationException("SQL mismatch.");
sum += connection.Command(command.CommandText, handler: new Parameters()).ExecuteScalar<long>(result.ToDapperParameters());
#endif
if (sum != 8) throw new InvalidOperationException("Unexpected SQLite result.");
if (args is ["--query-only"])
{
    Console.WriteLine($"checksum={sum}");
    return;
}
long allocated = 0;
#if !Ado && !Dapper
var first = plan.ToExpression((7, 1));
var second = plan.ToExpression((8, 1));
var row = new Order(7, 1, "open", 3);
if (!first.Compile(preferInterpretation: true)(row) || second.Compile(preferInterpretation: true)(row))
    throw new InvalidOperationException("Generated expressions must retain independent tenant values.");
var spec = Queries.Page().ToQuerySpec((7, [1], 1, 1));
if (spec.Skip != 1 || spec.Take != 1 || spec.SelectedFields is not [{ PropertyPath: nameof(Order.Id) }] ||
    !spec.Filter.ToExpression().Compile(preferInterpretation: true)(row))
    throw new InvalidOperationException("Generated page specification failed.");
command.Parameters.Clear();
var pair = plan.Prepare(command, SqlDialectKind.Sqlite);
pair.Bind((7, 0));
if ((long?)command.ExecuteScalar() != 4) throw new InvalidOperationException("Prepared predicate failed.");
using var pageCommand = connection.CreateCommand();
var page = Queries.Page().Prepare(pageCommand, SqlDialectKind.Sqlite);
page.Bind((7, [1], 1, 1));
if ((long?)pageCommand.ExecuteScalar() != 3) throw new InvalidOperationException("Generated page failed.");
page.Bind((7, [0], 0, 1));
if ((long?)pageCommand.ExecuteScalar() != 4) throw new InvalidOperationException("Generated page rebind failed.");
var keys = FrozenValues.Create(new[] { 1, 2, 3 });
var access = OrderFields.Id.In(keys).PrepareWith(OrderFields.Tenant, SqlDialect.Sqlite, map,
    new() { InStrategy = InExpansionStrategy.JsonEach });
using var scoped = connection.CreateCommand();
scoped.CommandText = select + access.Text;
access.Bind(7).ApplyTo(scoped);
if ((long?)scoped.ExecuteScalar() != 4) throw new InvalidOperationException("Fixed set membership failed.");
access.Bind(8).Rebind(scoped);
if ((long?)scoped.ExecuteScalar() != 2) throw new InvalidOperationException("Fixed set rebind failed.");
var name = Filter.For<Order>().Equal(OrderFields.Tag, "ok").ToSql(SqlDialect.Sqlite, map);
using var rebind = connection.CreateCommand();
name.ApplyTo(rebind);
for (int round = 0; round < 2; round++)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 1024; i++)
    {
        var hit = predicate.ToSql(SqlDialect.Sqlite, map);
        if (hit.Text != plan.GetSql(SqlDialectKind.Sqlite)) throw new InvalidOperationException("Cache mismatch.");
        name.Rebind(rebind);
        pair.Bind((7 + (i & 1), i & 1));
    }
    allocated = GC.GetAllocatedBytesForCurrentThread() - before;
}
if ((long?)command.ExecuteScalar() != 2) throw new InvalidOperationException("Prepared predicate rebind failed.");
if (allocated != 0) throw new InvalidOperationException($"Unexpected warm-path allocation: {allocated}.");
#endif
Console.WriteLine($"checksum={sum} warm_bytes={allocated}");

#if Dapper
internal sealed class HandParameters : CommandFactory<(int Tenant, int Status)>
{
    public override void AddParameters(in UnifiedCommand command, (int Tenant, int Status) args)
    {
        var parameters = ((SqliteCommand)command.Command!).Parameters;
        parameters.AddWithValue("@zp0", args.Tenant);
        parameters.AddWithValue("@zp1", args.Status);
    }
}
#elif !Ado
internal sealed class Parameters : CommandFactory<ZenDapperParameters>
{
    public override void AddParameters(in UnifiedCommand command, ZenDapperParameters args) =>
        args.AddParameters(command.Command!, null);
}

[ZenEntity]
internal sealed record Order([property: ZenColumn("tenant")] int Tenant, [property: ZenColumn("status")] int Status, string Tag, int Id);

internal static partial class Queries
{
    [ZenQuery(typeof(Order), "orders", nameof(Order.Id), Skip = "Offset", Take = "Limit", Dialects = SqlDialectFlags.Sqlite)]
    [ZenWhere(nameof(Order.Status), ZenOperator.In)]
    [ZenOrderBy(nameof(Order.Id))]
    internal static partial CompiledQuery<Order, (int Tenant, int[] Status, int Offset, int Limit)> Page();

    [ZenPredicate(typeof(Order), Dialects = SqlDialectFlags.Sqlite)]
    internal static partial CompiledPredicate<Order, (int Tenant, int Status)> ForTenant();
}
#endif
