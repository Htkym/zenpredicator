using CsCheck;

namespace ZenPredicator.Tests;

public sealed class CompositionTests
{
    private sealed record Row(int Tenant, int Id, int Score, string State);

    [Fact]
    public void AppendingToGroupedBranchesPreservesBothSnapshots()
    {
        Gen.Int[0, 10].Select(Gen.Int[0, 10], Gen.Int[-20, 20]).Sample((excluded, extra, start) =>
        {
            var scope = Filter.For<Row>().Equal(r => r.Tenant, start);
            for (int i = 0; i < excluded; i++) scope = scope.NotEqual(r => r.Id, i);
            var scores = Filter.For<Row>().Between(r => r.Score, start, start + 1);
            for (int i = 0; i < extra; i++) scores = scores.OrEqual(r => r.Score, start + 2 + i);

            var combined = scope.AndGroup(scores);
            var active = combined.Equal(r => r.State, "active");
            var closed = combined.Equal(r => r.State, "closed");
            var isActive = active.ToExpression().Compile(true);
            var isClosed = closed.ToExpression().Compile(true);

            var row = new Row(start, excluded, start, "active");
            if (isActive(row with { Tenant = start + 1 })) return false;
            for (int i = 0; i < excluded; i++)
                if (isActive(row with { Id = i })) return false;

            for (int score = start - 1; score <= start + extra + 2; score++)
            {
                var candidate = row with { Score = score };
                bool matches = score >= start && score <= start + extra + 1;
                if (isActive(candidate) != matches || isClosed(candidate)) return false;
                if (isClosed(candidate with { State = "closed" }) != matches) return false;
            }
            return true;
        }, iter: 64);
    }
}
