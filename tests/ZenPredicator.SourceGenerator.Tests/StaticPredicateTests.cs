using System.ComponentModel.DataAnnotations.Schema;
using Dapper;
using Microsoft.Data.Sqlite;
using VerifyXunit;

namespace ZenPredicator.SourceGenerator.Tests;

public enum OrderState : byte { Open, Paid }

[ZenEntity]
public sealed record Invoice(int TenantId, [property: Column("order_state")] OrderState State, [property: ZenColumn("tag")] string? Note);

public sealed class TagCriteria
{
    public required int TenantId { get; set; }
    public string? Note { get; set; }
}

[ZenPredicate(typeof(Invoice))]
public static partial class Invoices
{
    public static partial CompiledPredicate<Invoice, (int TenantId, OrderState State)> ByState();

    [ZenPredicate(typeof(Invoice), Dialects = SqlDialectFlags.Sqlite | SqlDialectFlags.PostgreSql)]
    public static partial CompiledPredicate<Invoice, TagCriteria> ByTag();
}

public class StaticPredicateTests
{
    [Fact]
    public async Task BuildWritesPlan()
    {
        var text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "ZenPredicatorPlan.md"),
            TestContext.Current.CancellationToken);
        await Verifier.Verify(text).DisableDiff();
    }

    [Fact]
    public void StaticSqlMatchesFluentTemplatesAndBindsProviderNames()
    {
        var plan = Invoices.ByState();
        var map = InvoiceFields.CreateMap();
        Assert.Same(map, InvoiceFields.CreateMap());
        var filter = Filter.For<Invoice>().Equal(InvoiceFields.TenantId, 3).Equal(InvoiceFields.State, OrderState.Paid);
        SqlDialect[] dialects = [SqlDialect.SqlServer, SqlDialect.PostgreSql, SqlDialect.Sqlite, SqlDialect.MySql, SqlDialect.MariaDb, SqlDialect.Oracle];
        foreach (var dialect in dialects)
        {
            var sql = filter.ToSql(dialect, map);
            Assert.Equal(sql.Text, plan.GetSql(dialect.Kind));
            using var command = new SqliteCommand();
            plan.ApplyTo(command, dialect.Kind, (3, OrderState.Paid));
            Assert.Equal(2, command.Parameters.Count);
            for (var i = 0; i < 2; i++)
            {
                Assert.Equal(sql.Parameters[i].Name, command.Parameters[i].ParameterName);
                Assert.Equal(sql.Parameters[i].Value, command.Parameters[i].Value);
            }
        }
    }

    [Fact]
    public void CapturesDtoValuesAndCompensatesNulls()
    {
        var plan = Invoices.ByTag();
        var args = new TagCriteria { TenantId = 1 };
        var predicate = plan.ToExpression(args).Compile(preferInterpretation: true);
        args.Note = "later";
        Assert.True(predicate(new Invoice(1, OrderState.Open, null)));
        Assert.False(predicate(new Invoice(1, OrderState.Open, "later")));
        Assert.False(predicate(new Invoice(2, OrderState.Open, null)));
        Assert.Throws<ZenPredicatorTranslationException>(() => plan.GetSql(SqlDialectKind.SqlServer));
        Assert.Contains("IS NOT DISTINCT FROM", plan.GetSql(SqlDialectKind.PostgreSql), StringComparison.Ordinal);
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        connection.Execute("CREATE TABLE invoices (TenantId INTEGER, tag TEXT)");
        connection.Execute("INSERT INTO invoices VALUES (1, NULL), (1, 'later'), (2, NULL)");
        var query = "SELECT rowid FROM invoices WHERE " + plan.GetSql(SqlDialectKind.Sqlite);
        var parameters = new Invoices.ByTagParameters(args, SqlDialectKind.Sqlite);
        args.Note = null;
        Assert.Equal(2L, connection.QuerySingle<long>(query, parameters));
        Assert.Equal(1L, connection.QuerySingle<long>(query, new Invoices.ByTagParameters(args, SqlDialectKind.Sqlite)));
    }
}
