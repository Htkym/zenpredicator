using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace ZenPredicator.Tests;

public sealed class ExpressionFrameTests
{
    private sealed record Row(int Id, int Tenant, int Region, int Score, string Name);

    private sealed class Data(DbContextOptions<Data> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder) => builder.Entity<Row>().HasKey(x => x.Id);
    }

    [Fact]
    public void RebindingAFilterKeepsSqlParameterizedAndIsolatesItsValues()
    {
        using var data = new Data(new DbContextOptionsBuilder<Data>().UseSqlite("Data Source=:memory:").Options);
        data.Database.OpenConnection();
        data.Database.EnsureCreated();
        var first = new Row(1, 42, 13, 72, "alpha");
        var second = new Row(2, 89, 51, 10, "beta");
        data.AddRange(first, second);
        data.SaveChanges();

        static Filter<Row> Shape(Row row) => Filter.For<Row>().Equal(x => x.Tenant, row.Tenant)
            .AndGroup(g => g.Between(x => x.Id, row.Id - 1, row.Id + 1).NotEqual(x => x.Id, row.Id + 2))
            .Between(x => x.Score, row.Score - 1, row.Score + 1)
            .Equal(x => x.Region, row.Region).Equal(x => x.Id, row.Id);

        string Execute(Filter<Row> filter, int id)
        {
            var query = data.Set<Row>().Where(filter.ToExpression());
            var sql = query.ToQueryString();
            Assert.Equal(id, query.Single().Id);
            return sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..];
        }

        var a = Shape(first);
        var b = Shape(second);
        var sql = Execute(a, first.Id);
        Assert.Contains("@", sql, StringComparison.Ordinal);
        Assert.Equal(sql, Execute(b, second.Id));
        Assert.Equal(sql, Execute(a, first.Id));
        Assert.NotSame(a.ToExpression().Body, a.ToExpression().Body);
    }

    [Fact]
    public void RepeatedCallsRespectTheirOwnTranslationHooks()
    {
        var filter = Filter.For<Row>().Equal(x => x.Tenant, 1).Like(x => x.Name, "%");
        var row = new Row(2, 1, 3, 4, "sample");
        var accepted = filter.ToExpression(new() { Like = static (_, _) => Expression.Constant(true) });
        var rejected = filter.ToExpression(new() { Like = static (_, _) => Expression.Constant(false) });
        Assert.True(accepted.Compile(true)(row));
        Assert.False(rejected.Compile(true)(row));
        Assert.Throws<ZenPredicatorTranslationException>(() => filter.ToExpression());
    }

    private sealed record Blob(byte[]? Data);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BinaryConditionsCompareContentsAndKeepOriginalBytes(bool interpret)
    {
        var field = FieldRef<Blob, byte[]?>.Create(x => x.Data, true);
        byte[] input = [1, 2];
        byte[]?[] set = [input, [], null, input];
        var root = Filter.For<Blob>();
        var equal = root.Equal(field, input);
        var different = root.NotEqual(field, input);
        var inside = root.In(field, set);
        var outside = root.NotIn(field, set);
        input[0] = 9;
        set[1] = [3];
        Blob[] rows = [new([1, 2]), new([9, 2]), new([]), new(null), new([1, 2, 0])];

        foreach (var cache in new[] { true, false })
        {
            bool[] Run(Filter<Blob> filter) => rows.Select(filter.ToExpression(new() { UseCache = cache }).Compile(interpret)).ToArray();
            Assert.Equal([true, false, false, false, false], Run(equal));
            Assert.Equal([false, true, true, true, true], Run(different));
            Assert.Equal([true, false, true, true, false], Run(inside));
            Assert.Equal([false, true, false, false, true], Run(outside));
        }
    }

    [Fact]
    public void MutatingAnExposedByteArrayCannotAffectAnotherBinding()
    {
        var filter = Filter.For<Blob>().Equal(x => x.Data, new byte[] { 1, 2 });
        byte[] ReadBytes()
        {
            var comparison = Assert.IsAssignableFrom<BinaryExpression>(filter.ToExpression().Body);
            return Expression.Lambda<Func<byte[]>>(comparison.Right).Compile(true)();
        }

        var first = ReadBytes();
        first[0] = 9;
        Assert.Equal(new byte[] { 1, 2 }, ReadBytes());
    }
}
