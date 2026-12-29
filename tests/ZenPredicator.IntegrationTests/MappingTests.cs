using Microsoft.EntityFrameworkCore;

namespace ZenPredicator.IntegrationTests;

public sealed class MappingTests
{
    [Fact]
    public void Same_table_paths_and_column_facets_come_from_the_store_model()
    {
        using var db = new OrdersContext(new DbContextOptionsBuilder<OrdersContext>().UseSqlite("Data Source=:memory:").Options);
        var map = db.Model.CreateEntityMap<Order>();

        var number = map.GetColumn(nameof(Order.OrderNumber));
        Assert.Equal("order_no", number.ColumnName);
        Assert.Equal(64, number.Size);
        Assert.True(number.IsAnsiString);
        Assert.False(number.IsNullable);
        Assert.True(map.GetColumn(nameof(Order.Note)).IsNullable);
        Assert.Equal((byte)14, map.GetColumn(nameof(Order.Price)).Precision);
        Assert.Equal((byte)2, map.GetColumn(nameof(Order.Price)).Scale);
        Assert.Equal("shipping_zone", map.GetColumn("Shipping.Zone").ColumnName);
        Assert.Equal("audit_source", map.GetColumn("Audit.Source").ColumnName);
        Assert.Equal(21, map.GetColumn(nameof(Order.Stage)).ValueConverter!(OrderStatus.Shipped));
        var ignored = Filter.For<Order>().Equal(OrderFields.SearchTerm, "ignored");
        Assert.Throws<ZenPredicatorTranslationException>(() => ignored.ToSql(SqlDialect.Sqlite, map));
        var custom = db.Model.CreateEntityMap<Order>(b => b.Column(x => x.OrderNumber, "custom_number"));
        Assert.Equal("custom_number", custom.GetColumn(nameof(Order.OrderNumber)).ColumnName);
        Assert.Equal("order_no", map.GetColumn(nameof(Order.OrderNumber)).ColumnName);
    }

    [Fact]
    public void Unmapped_or_ambiguous_columns_and_stateful_converters_fail_explicitly()
    {
        using var db = new UnsupportedContext();
        Assert.Throws<ZenPredicatorTranslationException>(() => db.Model.CreateEntityMap<Order>());
        Assert.Throws<ZenPredicatorTranslationException>(() => db.Model.CreateEntityMap<Shadow>());
        Assert.Throws<ZenPredicatorTranslationException>(() => db.Model.CreateEntityMap<Base>());
        Assert.Throws<ZenPredicatorTranslationException>(() => db.Model.CreateEntityMap<Derived>());
        Assert.Throws<ZenPredicatorTranslationException>(() => db.Model.CreateEntityMap<Split>());
        var error = Assert.Throws<ZenPredicatorTranslationException>(() => db.Model.CreateEntityMap<Stateful>());
        Assert.Contains(nameof(Stateful.Code), error.Message, StringComparison.Ordinal);
    }

    private sealed class UnsupportedContext : DbContext
    {
        private readonly int offset = 50;

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSqlite("Data Source=:memory:");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Stateful>().Property(x => x.Code).HasConversion(x => x + offset, x => x - offset);
            modelBuilder.Entity<Shadow>().Property<string>("Tenant");
            modelBuilder.Entity<Base>().UseTptMappingStrategy().ToTable("Base");
            modelBuilder.Entity<Derived>().ToTable("Derived");
            modelBuilder.Entity<Split>().OwnsOne(x => x.Shipping, owned => owned.ToTable("Address"));
        }
    }

    private sealed class Stateful
    {
        public int Id { get; init; }
        public int Code { get; init; }
    }

    private sealed class Shadow
    {
        public int Id { get; init; }
    }

    private class Base
    {
        public int Id { get; init; }
    }

    private sealed class Derived : Base
    {
        public int Code { get; init; }
    }

    private sealed class Split
    {
        public int Id { get; init; }
        public required Address Shipping { get; init; }
    }
}
