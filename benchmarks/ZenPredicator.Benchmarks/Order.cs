using System.Linq.Expressions;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ZenPredicator.Benchmarks;

[ZenEntity]
public sealed class Order
{
    public int Id { get; init; }
    public int TenantId { get; init; }
    public int Status { get; init; }
    public int Amount { get; init; }
    public int? Priority { get; init; }
    public string? Note { get; init; }
}

internal static class Data
{
    public const string Select = "SELECT Id FROM Orders ";
    public const string Where = "WHERE TenantId = @tenant AND Status = @status";
    public const int Status = 3;
    public const string Needle = @"%_\[";
    public static readonly Order[] Rows = Enumerable.Range(1, 80).Select(i => new Order
    {
        Id = i,
        TenantId = i % 4 + 1,
        Status = i % 5,
        Amount = i * 11 % 100,
        Priority = i % 4 == 0 ? null : i % 7,
        Note = (i % 5) switch { 0 => null, 1 => "x" + Needle + "y", 2 => @"xx\[", 3 => "plain", _ => "" }
    }).ToArray();

    public static bool Single(Order row, int tenant) => row.TenantId == tenant;
    public static bool Pair(Order row, int tenant) => Single(row, tenant) && row.Status == Status;
    public static bool Nested(Order row, int tenant) =>
        Single(row, tenant) && row.Status is 1 or 3 && row.Amount is >= 20 and < 80;
    public static bool Pattern(Order row, int _) =>
        row.Priority != Status && row.Note?.Contains(Needle, StringComparison.Ordinal) == true;

    public static void Ensure(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Unexpected benchmark output.");
    }

    public static void Check(int tenant, Expression<Func<Order, bool>> expression, Func<Order, int, bool> predicate)
    {
        var actual = Rows.AsQueryable().Where(expression).AsEnumerable().Select(row => row.Id);
        Ensure(actual.SequenceEqual(Matches(predicate, tenant)));
    }

    public static IEnumerable<int> Matches(Func<Order, int, bool> predicate, int tenant) =>
        Rows.Where(row => predicate(row, tenant)).Select(row => row.Id);

    public static SqliteConnection Open()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        connection.Execute("CREATE TABLE Orders (Id INTEGER PRIMARY KEY, TenantId INTEGER, Status INTEGER, Amount INTEGER, Priority INTEGER, Note TEXT)");
        connection.Execute("INSERT INTO Orders VALUES (@Id, @TenantId, @Status, @Amount, @Priority, @Note)", Rows);
        return connection;
    }

    public static void CheckSql(string text, object? parameters, IEnumerable<int> expected, bool ordered = false)
    {
        using var connection = Open();
        var ids = connection.Query<int>(text, parameters);
        Ensure((ordered ? ids : ids.Order()).SequenceEqual(expected));
    }

    public static void CheckPair(int tenant, string text, object? parameters) =>
        CheckSql(text, parameters, Matches(Pair, tenant));
}
