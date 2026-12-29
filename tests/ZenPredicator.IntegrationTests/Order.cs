using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace ZenPredicator.IntegrationTests;

[ZenEntity]
public sealed partial class Order
{
    public int Id { get; init; }
    public int TenantId { get; init; }
    [Column("order_no")]
    public required string OrderNumber { get; init; }
    public string? Note { get; init; }
    public byte[]? BinaryKey { get; init; }
    public string? SearchTerm { get; init; }
    public int? Amount { get; init; }
    public decimal Price { get; init; }
    public bool Active { get; init; }
    public DateOnly InvoiceDate { get; init; }
    public TimeOnly CreatedAt { get; init; }
    public Guid Token { get; init; }
    public OrderStatus Status { get; init; }
    public OrderStatus Stage { get; init; }
    public required Address Shipping { get; init; }
    public required Audit Audit { get; init; }
    public List<OrderLine> Lines { get; } = [];
}

public sealed class OrderLine
{
    public int Id { get; init; }
    public int OrderId { get; init; }
    public int? Units { get; init; }
}

public enum OrderStatus
{
    New,
    Shipped,
    Cancelled
}

public sealed class Address
{
    public int Zone { get; init; }
}

public sealed class Audit
{
    public required string Source { get; init; }
}

public sealed class RangeCriteria
{
    private int _value;
    public (int From, int To) Id => (++_value, _value);
}

public sealed class LookupCriteria(int id, Action read)
{
    public int Id => id;
    public int TenantId
    {
        get
        {
            read();
            return id + 1;
        }
    }
}

public interface ITenantCriteria
{
    int TenantId { get; }
}

public interface IOrderCriteria : ITenantCriteria
{
    OrderStatus Status { get; }
}

public sealed record OrderCriteria(int TenantId, OrderStatus Status) : IOrderCriteria;

public abstract class TenantScope(int tenant)
{
    private readonly int _tenant = tenant;
    public ref readonly int TenantId => ref _tenant;
}

public sealed class ScopedLookup(int tenant, int id) : TenantScope(tenant)
{
    private new int TenantId => -base.TenantId;
    public int Id { get; } = id;
}

public sealed class StaticLookup(int tenant, int id) : TenantScope(tenant)
{
    public new static int TenantId => 0;
    public int Id { get; } = id;
}

public sealed class NoteCriteria(string? note, Action read)
{
    public string? Note
    {
        get
        {
            read();
            return note;
        }
    }
}

public static partial class OrderQueries
{
    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, NoteCriteria> WithNote();

    [ZenPredicate(typeof(Order))]
    [ZenWhere(nameof(Order.Id), ZenOperator.NotEqual)]
    public static partial CompiledPredicate<Order, (int TenantId, int Id)> ExceptId();

    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, StaticLookup> ByStaticLookup();

    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, ScopedLookup> ByScopedId();

    [ZenNpgsqlBinding]
    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, LookupCriteria> Lookup();

    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id))]
    [ZenWhere(nameof(Order.Id), ZenOperator.Between)]
    public static partial CompiledQuery<Order, RangeCriteria> Range();

    [ZenNpgsqlBinding]
    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id), Take = "Limit")]
    [ZenOrderBy(nameof(Order.Price))]
    public static partial CompiledQuery<Order, (int TenantId, int Limit)> Cheapest();

    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id), nameof(Order.OrderNumber), Skip = "Offset", Take = "Limit")]
    [ZenWhere(nameof(Order.OrderNumber), ZenOperator.StartsWith)]
    [ZenWhere(nameof(Order.Amount), ZenOperator.In)]
    [ZenOrderBy(nameof(Order.Amount), SortDirection.Descending, NullSortOrder.NullsFirst)]
    [ZenOrderBy(nameof(Order.Id))]
    public static partial CompiledQuery<Order, (int TenantId, string OrderNumber, int?[] Amount, int Offset, int Limit)> Page();

    [ZenPredicate(typeof(Order))]
    [ZenWhere(nameof(Order.Amount), ZenOperator.NotEqual)]
    [ZenWhere(nameof(Order.Note), ZenOperator.Contains)]
    public static partial CompiledPredicate<Order, (int? Amount, string Note)> Search();

    [ZenPredicate(typeof(Order))]
    [ZenWhere(nameof(Order.Note), ZenOperator.EndsWith)]
    [ZenWhere(nameof(Order.Id), ZenOperator.Between)]
    [ZenWhere(nameof(Order.Amount), ZenOperator.NotIn)]
    public static partial CompiledPredicate<Order, (string Note, (int Min, int Max) Id, int?[] Amount)> Exclude();

    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, IOrderCriteria> ByTenantAndStatus();

    [ZenNpgsqlBinding]
    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id))]
    [ZenOrderBy(nameof(Order.Id))]
    public static partial CompiledQuery<Order, IOrderCriteria> MatchingIds();
}

internal sealed class OrdersContext(DbContextOptions<OrdersContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var orders = modelBuilder.Entity<Order>().ToTable("Orders");
        orders.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
        modelBuilder.Entity<OrderLine>().ToTable("OrderLines").Property(l => l.Id).ValueGeneratedNever();
        orders.Ignore(x => x.SearchTerm);
        orders.Property(x => x.Id).ValueGeneratedNever();
        orders.Property(x => x.OrderNumber).HasMaxLength(64).IsUnicode(false);
        orders.Property(x => x.Price).HasPrecision(14, 2);
        orders.Property(x => x.Stage).HasConversion(stage => (int)stage + 20, value => (OrderStatus)(value - 20));
        orders.OwnsOne(x => x.Shipping).Property(x => x.Zone).HasColumnName("shipping_zone");
        orders.ComplexProperty(x => x.Audit).Property(x => x.Source).HasColumnName("audit_source");
    }

    public static IEnumerable<Order> Seed()
    {
        string?[] notes = [null, "", " ", "Abc", "aBC", "100%", "_end", "[a-z]", @"a\b", "O'Neil", "%_", "a%_b", "'", "x'; DROP TABLE Orders; --", "α", "Α", " abc ", "%begin", "a_z", @"\end", @"middle\", "[", "z[a-z]", "A"];
        for (int i = 0; i < 96; i++)
        {
            yield return new Order
            {
                Id = i + 1,
                TenantId = i % 3 + 1,
                OrderNumber = "SO-" + i.ToString("D3", CultureInfo.InvariantCulture),
                Note = notes[i % notes.Length],
                BinaryKey = (i % 4) switch { 0 => null, 1 => [], 2 => [1, 2], _ => [1, 3] },
                Amount = i % 5 == 0 ? null : i % 11 - 5,
                Price = i switch { 0 => 10m, 3 => 2m, _ => 123.45m + i },
                Active = i % 2 == 0,
                InvoiceDate = new DateOnly(2024, 2, 24).AddDays(i % 14),
                CreatedAt = new TimeOnly(10, 30, 35, i % 3 * 250),
                Token = new Guid(i + 1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10),
                Status = (OrderStatus)(i / 3 % 3),
                Stage = (OrderStatus)(i / 7 % 3),
                Shipping = new Address { Zone = i % 7 },
                Audit = new Audit { Source = i % 2 == 0 ? "retail" : "warehouse" }
            };
        }
    }
}
