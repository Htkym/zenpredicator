using System.Linq.Expressions;
using CsCheck;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ZenPredicator.Tests;

public sealed class FilterTests
{
    private sealed record Row(int Id, int Tenant, string Name, string? Note, int? Score, bool Active);
    private sealed record Envelope(Row Item);
    private static readonly Row First = new(1, 42, "A", null, null, false);
    private static readonly Row Second = new(2, 5, "Beta", "", 0, true);
    private static readonly FieldRef<Row, int> Tenant = FieldRef<Row, int>.Create(x => x.Tenant, false, 0);
    private static readonly FieldRef<Row, string> Name = FieldRef<Row, string>.Create(x => x.Name, false, 1);

    [Fact]
    public void AbsentAndExplicitNullHaveDifferentContracts()
    {
        Optional<string?> absent = default;
        var nil = Optional<string?>.Specified(null);
        Assert.NotEqual(absent, nil);
        Assert.Throws<InvalidOperationException>(() => absent.Value);
        Assert.True(nil.TryGetValue(out var value));
        Assert.Null(value);
        var empty = Filter.For<Row>();
        Assert.Same(empty, empty.EqualIfSpecified(x => x.Note, absent));
        Assert.Same(empty, empty.EqualIfSpecified(x => x.Note, (string?)null));
        Assert.True(empty.EqualIfSpecified(x => x.Note, nil).ToExpression().Compile()(First));
        Assert.False(empty.EqualIfSpecified(x => x.Note, nil).ToExpression().Compile()(Second));
        Assert.Same(empty, empty.EqualIfSpecified(x => x.Name, "  ", StringPresencePolicy.IgnoreWhiteSpace));
        Assert.True(empty.EqualIfSpecified(x => x.Note, "").EqualIfSpecified(x => x.Score, 0).ToExpression().Compile()(Second));
        Assert.True(empty.EqualIfSpecified(x => x.Active, false).ToExpression().Compile()(First));
        int? missing = null;
        Assert.Same(empty, empty.GreaterThanIfSpecified(x => x.Id, missing).BetweenIfSpecified(Tenant, missing, 7));
        Assert.Throws<ZenPredicatorTranslationException>(() => empty.ToExpression());
        Assert.False(empty.ToExpression(new() { EmptyFilterBehavior = EmptyFilterBehavior.MatchNone }).Compile()(First));
    }

    [Fact]
    public void OptionalDisjunctionCannotChangeMandatoryConditions()
    {
        var tenant = Filter.For<Row>().Equal(Tenant, 42);
        var optional = !Filter.For<Row>().Equal(x => x.Id, 1) | Filter.True<Row>();
        var scope = ScopedFilter<Row>.Create(tenant, optional);
        var matches = scope.ToExpression().Compile();
        Assert.True(matches(First));
        Assert.False(matches(Second));
        Assert.False(scope.WithOptional(!optional).ToExpression().Compile()(First));
        Assert.True(tenant.ToExpression().Compile()(First));
        Assert.Throws<ArgumentException>(() => ScopedFilter<Row>.Create(Filter.For<Row>()));
        Assert.Same(tenant, tenant.OrGroupIf(false, _ => throw new InvalidOperationException()).AndGroup(g => g));
        Assert.Same(tenant, tenant.AndGroupIf(false, _ => throw new InvalidOperationException()).OrGroup(g => g));
    }

    [Fact]
    public void SelectorsMustBePathsAndUnsupportedNodesFailClosed()
    {
        var empty = Filter.For<Row>();
        Assert.Throws<ZenPredicatorTranslationException>(() => empty.Equal(x => x.Id + 1, 2));
        Assert.Throws<ZenPredicatorTranslationException>(() => empty.Equal(x => x.Name.Trim(), "A"));
        Assert.Throws<ZenPredicatorTranslationException>(() => empty.Equal(x => First.Id, 1));
        Assert.Throws<ZenPredicatorTranslationException>(() => empty.RawSql("id = {0}", 1).ToExpression());
        Assert.Throws<ZenPredicatorTranslationException>(() => empty.Like(x => x.Name, "%").ToExpression());
        Assert.True(Filter.For<Envelope>().Equal(x => x.Item.Id, 1).ToExpression().Compile()(new(First)));
        Assert.Same(EntityExpressionParser.Parse<Row, int>(x => x.Id), EntityExpressionParser.Parse<Row, int>(r => r.Id));
    }

    [Fact]
    public void LargeMembershipSnapshotsOwnAllValues()
    {
        var ids = Enumerable.Range(1, 3000).Select(id => (long)id).ToArray();
        var field = EntityExpressionParser.Parse<LongRow, long>(x => x.Id);
        var predicate = Filter.For<LongRow>().In(field, ids.AsSpan());
        Array.Clear(ids);
        var matches = predicate.ToExpression().Compile(preferInterpretation: true);
        Assert.True(matches(new LongRow(1)));
        Assert.True(matches(new LongRow(3000)));
        Assert.False(matches(new LongRow(0)));
    }

    private sealed record LongRow(long Id);

    [Fact]
    public void CollectionsAreSnapshotsAndEmptyIsNotUnspecified()
    {
        var empty = Filter.For<Row>();
        int?[] scores = [null, 0];
        var included = empty.In(x => x.Score, scores);
        var excluded = empty.NotIn(x => x.Score, scores);
        scores[1] = 9;
        Assert.True(included.ToExpression().Compile()(First));
        Assert.True(included.ToExpression().Compile()(Second));
        Assert.False(excluded.ToExpression().Compile()(First));
        Assert.True(excluded.ToExpression().Compile()(Second with { Score = 9 }));
        var collection = new List<int> { First.Tenant };
        var fixedSet = empty.In(Tenant, collection);
        collection.Clear();
        Assert.True(fixedSet.ToExpression().Compile()(First));
        Assert.Same(empty, empty.InIfSpecified(Tenant, (IEnumerable<int>?)null));
        int[]? absent = null;
        Assert.Same(empty, empty.InIfSpecified(Tenant, absent));
        Assert.Same(empty, empty.NotInIfSpecified(x => x.Tenant, absent));
        Assert.Same(empty, empty.InIfSpecified(x => x.Id, null));
        Assert.False(empty.InIfSpecified(Tenant, []).ToExpression().Compile()(First));
        Assert.Same(empty, empty.EqualIfSpecified(x => x.Note, null));
        Assert.False(empty.InIfSpecified(Tenant, Array.Empty<int>()).ToExpression().Compile()(First));
        Assert.True(empty.NotIn(Tenant, Array.Empty<int>()).ToExpression().Compile()(First));
        Assert.True(empty.Contains(Name, " a ", StringMatchOptions.TrimInput | StringMatchOptions.IgnoreCase)
            .ToExpression().Compile()(First));
    }

    [Fact]
    public void BoundsAndBooleanCompositionMatchIndependentTruthTable()
    {
        Gen.Int[-20, 20].Select(Gen.Int[-20, 20], Gen.Int[-20, 20], Gen.Int[0, 3]).Sample((a, b, x, mode) =>
        {
            var range = Filter.For<Row>().Between(r => r.Id, a, b, (RangeBounds)mode);
            var greater = Filter.For<Row>().GreaterThan(r => r.Id, 5);
            var expected = (mode is 0 or 2 ? a <= x : a < x) && (mode is 0 or 3 ? x <= b : x < b);
            var row = First with { Id = x };
            return (!!range).ToExpression().Compile(true)(row) == expected &&
                (!(range | greater)).ToExpression().Compile(true)(row) == (!expected && x <= 5);
        }, iter: 128);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Filter.For<Row>().Between(Tenant, 10, 1, invalid: InvalidRangeBehavior.Throw));
    }

    private sealed record Batch(Envelope[] Items);

    [Fact]
    public void AnUncachedMemberCanMoveBetweenTheRootAndAQuantifierWithoutCapturingEitherInput()
    {
        var tenant = FieldRef<Envelope, int>.Create(x => x.Item.Tenant, false);
        var options = new ExpressionCompileOptions { UseCache = false };
        var first = Filter.For<Envelope>().Equal(tenant, First.Tenant);
        var outer = first.ToExpression(options);
        var other = Filter.For<Envelope>().Equal(tenant, Second.Tenant);
        var nested = Filter.For<Batch>().Any(x => x.Items, other).ToExpression(options);
        var parameter = Expression.Parameter(typeof(Envelope), "envelope");
        new ExpressionCheck(parameter).Visit(tenant.Access(parameter));
        var rebound = other.ToExpression(options);
        Assert.NotSame(outer.Body, first.ToExpression(options).Body);
        Assert.True(outer.Compile(true)(new(First)));
        Assert.False(rebound.Compile(true)(new(First)));
        var matches = nested.Compile(true);
        Assert.False(matches(new([new(First)])));
        Assert.True(matches(new([new(First), new(Second)])));
    }

    [Fact]
    public void ExplicitAccessorsKeepTheirPerTranslationBehavior()
    {
        var member = nameof(Row.Tenant);
        var field = new FieldRef<Row, int>(member, member, false, parameter => Expression.Property(parameter, member));
        var filter = Filter.For<Row>().Equal(field, First.Tenant);
        var byTenant = filter.ToExpression();
        member = nameof(Row.Id);
        var byId = filter.ToExpression();
        Assert.True(byTenant.Compile(true)(First));
        Assert.False(byId.Compile(true)(First));
    }

    [Fact]
    public void EachExpressionUsesOneEntityParameterAndHoldsValuesOutsideItsShape()
    {
        var filter = Filter.For<Row>();
        for (int i = 0; i < 12; i++) filter = filter.OrEqual(x => x.Id, i);
        var expression = filter.ToExpression();
        new ExpressionCheck(expression.Parameters.Single()).Visit(expression);
        var predicate = expression.Compile();
        Assert.True(predicate(First with { Id = 11 }));
        Assert.False(predicate(First with { Id = 12 }));
    }

    private sealed class ExpressionCheck(ParameterExpression parameter) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            Assert.Same(parameter, node);
            return node;
        }

        protected override Expression VisitInvocation(InvocationExpression node) => throw new InvalidOperationException();
        protected override Expression VisitConstant(ConstantExpression node)
        {
            Assert.IsNotType<int>(node.Value);
            return node;
        }
    }

    private sealed class Data(DbContextOptions<Data> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder) => builder.Entity<Row>().HasKey(x => x.Id);
    }

    [Fact]
    public void SqliteTranslatesCapturedValuesAndNestedGroupsWithoutClientEvaluation()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var context = new Data(new DbContextOptionsBuilder<Data>().UseSqlite(connection).Options);
        context.Database.EnsureCreated();
        context.AddRange(First, Second);
        context.SaveChanges();
        context.ChangeTracker.Clear();
        foreach (var row in new[] { First, Second })
        {
            var spec = Filter.For<Row>().Equal(Tenant, row.Tenant)
                .AndGroup(g => g.In(x => x.Id, 1, 2).OrIsNull(x => x.Note))
                .StartsWith(x => x.Name, row.Name[..1]);
            var query = context.Set<Row>().Where(spec.ToExpression());
            var sql = query.ToQueryString();
            Assert.Contains("WHERE", sql, StringComparison.Ordinal);
            Assert.Contains("@", sql, StringComparison.Ordinal);
            Assert.Equal(row.Id, query.Single().Id);
        }
    }
}
