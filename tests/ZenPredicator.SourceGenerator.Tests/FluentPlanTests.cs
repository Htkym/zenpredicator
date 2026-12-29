using System.Data;
using Microsoft.Data.Sqlite;

namespace ZenPredicator.SourceGenerator.Tests;

public class FluentPlanTests
{
    private const string Model = """
        using System.Data;
        using ZenPredicator;
        public abstract record Tenant([property: ZenColumn("tenant")] int TenantId);
        [ZenEntity]
        public sealed record Row(int TenantId, int? Status, string? Note) : Tenant(TenantId);
        public sealed record Request(string? Keyword, int TenantId, int Status, long Version = 0, long? Option = null);
        """;

    [Fact]
    public void BindsSelectorsInPlanOrderAndRespectsDialect()
    {
        var source = Model + """

            public static partial class Queries
            {
                [ZenPlan(Dialects = SqlDialectFlags.Sqlite)]
                public static void DefineSearch(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.TenantId)
                        .NotEqual(x => x.Status, a => a.Status)
                        .Contains(x => x.Note, a => a.Keyword);

                public static string Run(IDbCommand command)
                {
                    var args = new Request("%_", 42, 3);
                    var predicate = Search().ToExpression(args).Compile(preferInterpretation: true);
                    if (!predicate(new Row(42, null, "%_")) || predicate(new Row(41, null, "%_")))
                        throw new System.InvalidOperationException();
                    Search().Prepare(command, SqlDialectKind.Sqlite).Bind(args);
                    return Search().GetSql(SqlDialectKind.Sqlite);
                }
            }
            """;
        var run = Compiler.CompileQuery<Func<IDbCommand, string>>(source);
        using var command = new SqliteCommand();
        Assert.Equal("\"tenant\" = @zp0 AND \"Status\" IS NOT @zp1 AND \"Note\" LIKE @zp2 ESCAPE '\\'", run(command));
        Assert.Equal([42, 3, @"%\%\_%"], command.Parameters.Cast<SqliteParameter>().Select(p => p.Value));
    }

    [Fact]
    public void ResolvesTheSelectedBaseAndHiddenPropertiesForEachShape()
    {
        const string source = """
            using System.Data;
            using ZenPredicator;
            public class Tenant
            {
                [ZenColumn("tenant")] public int TenantId => 42;
                [ZenColumn("base_state")] public int State => 1;
            }
            [ZenEntity]
            public sealed class Row : Tenant
            {
                [ZenColumn("state")] public new int State => 3;
                public string? Note => null;
            }
            public class Inputs
            {
                public int Id => 42;
                public int Status => 2;
            }
            public sealed class Request : Inputs
            {
                public new int Status => 3;
                public string? Pattern => null;
            }
            public static partial class Queries
            {
                [ZenPlan]
                public static void DefineFixed(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.Id).Equal(x => x.State, a => a.Status);
                [ZenPlan]
                public static void DefineOptional(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.Id).Equal(x => x.State, a => a.Status)
                        .ContainsIfSpecified(x => x.Note, a => a.Pattern);

                public static string Run(IDbCommand command, bool optional)
                {
                    var request = new Request();
                    if (optional)
                    {
                        var result = Optional(request, SqlDialect.Sqlite);
                        result.ApplyTo(command);
                        return result.Text;
                    }
                    if (!Fixed().ToExpression(request).Compile(preferInterpretation: true)(new Row()))
                        throw new System.InvalidOperationException();
                    Fixed().ApplyTo(command, SqlDialectKind.Sqlite, request);
                    return Fixed().GetSql(SqlDialectKind.Sqlite);
                }
            }
            """;
        var run = Compiler.CompileQuery<Func<IDbCommand, bool, string>>(source);
        foreach (var optional in new[] { false, true })
        {
            using var command = new SqliteCommand();
            Assert.Equal("\"tenant\" = @zp0 AND \"state\" = @zp1", run(command, optional));
            Assert.Equal([42, 3], command.Parameters.Cast<SqliteParameter>().Select(p => p.Value));
        }
    }

    [Fact]
    public void OptionalSlotsAreReadOnceInOrderAndDoNotReuseStaleCommands()
    {
        const string source = """
            using System.Data;
            using ZenPredicator;
            [ZenEntity]
            public record Row(int TenantId, int Status, string? Note, int Region);
            public sealed class Request(int mask)
            {
                private int next;
                public int TenantId => ++next;
                public int? Status => ++next == 2 && (mask & 1) != 0 ? 4 : null;
                public string? Keyword => ++next == 3 && (mask & 2) != 0 ? (mask == 2 ? "" : "%") : null;
                public int? Region => ++next != 4 || mask < 0 ? throw new System.ArithmeticException() : (mask & 4) != 0 ? 9 : null;
            }
            public static partial class Queries
            {
                [ZenPlan]
                public static void DefineSearch(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.TenantId)
                        .EqualIfSpecified(x => x.Status, a => a.Status)
                        .ContainsIfSpecified(x => x.Note, a => a.Keyword)
                        .NotEqualIfSpecified(x => x.Region, a => a.Region);

                public static string Run(IDbCommand command, int mask)
                {
                    if (mask == -2) return default(SearchPredicate).Text;
                    var result = Search(new Request(mask), SqlDialect.Sqlite);
                    result.ApplyTo(command);
                    return result.Text;
                }
            }
            """;
        var run = Compiler.CompileQuery<Func<IDbCommand, int, string>>(source);
        using var command = new SqliteCommand();
        Assert.Throws<ArithmeticException>(() => run(command, -1));
        Assert.Throws<InvalidOperationException>(() => run(command, -2));
        Assert.Empty(command.Parameters);
        for (int mask = 0; mask < 8; mask++)
        {
            command.Parameters.Clear();
            command.Parameters.AddWithValue("@t", 17);
            var sql = run(command, mask);
            var values = new List<object> { 1 };
            if ((mask & 1) != 0) values.Add(4);
            if ((mask & 2) != 0) values.Add(mask == 2 ? "%%" : @"%\%%");
            if ((mask & 4) != 0) values.Add(9);
            Assert.StartsWith("\"TenantId\" = @zp0", sql, StringComparison.Ordinal);
            Assert.Throws<ZenPredicatorTranslationException>(() => run(command, 0));
            Assert.Equal(17, command.Parameters["@t"].Value);
            Assert.Equal(values.Select((value, i) => ($"@zp{i}", value)),
                command.Parameters.Cast<SqliteParameter>().Skip(1).Select(p => (p.ParameterName, p.Value!)));
        }
        command.Parameters.Clear();
        command.Parameters.AddWithValue(":ZP3", 99);
        Assert.Throws<ZenPredicatorTranslationException>(() => run(command, 0));
        Assert.Equal(99, Assert.Single(command.Parameters.Cast<SqliteParameter>()).Value);
    }

    [Theory]
    [InlineData("plan.Equal(x => x.TenantId, a => a.TenantId + 1);")]
    [InlineData("plan.Equal(x => x.TenantId, a => a.TenantId); plan.Contains(x => x.Note, a => a.Keyword);")]
    [InlineData("if (true) plan.Equal(x => x.TenantId, a => a.TenantId);")]
    [InlineData("plan.Equal<long>(x => x.TenantId, a => a.Version);")]
    [InlineData("plan.Contains(x => x.Note, a => a.Keyword).EqualIfSpecified<long>(x => x.TenantId, a => a.Option);")]
    public void RejectsUnsupportedDefinitionsWithoutDroppingConditions(string body)
    {
        var source = Model + $$"""

            public static partial class Queries
            {
                [ZenPlan]
                public static void DefineSearch(IQueryPlan<Row, Request> plan) { {{body}} }
            }
            """;
        var result = Compiler.Driver().RunGenerators(Compiler.Create(source), TestContext.Current.CancellationToken).GetRunResult();
        Assert.Equal("ZPRD0011", Assert.Single(result.Diagnostics).Id);
    }

    [Fact]
    public void RejectsContradictoryOperationAttributes()
    {
        var source = Model + """

            public static partial class Queries
            {
                [ZenPlan, ZenWhere(nameof(Row.TenantId), ZenOperator.NotEqual)]
                public static void DefineSearch(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.TenantId);
            }
            """;
        var result = Compiler.Driver().RunGenerators(Compiler.Create(source), TestContext.Current.CancellationToken).GetRunResult();
        Assert.Equal("ZPRD0011", Assert.Single(result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("Parameters", "")]
    [InlineData("Predicate", ".ContainsIfSpecified(x => x.Note, a => a.Keyword)")]
    [InlineData("Expressions", "")]
    public void ReportsConflictsBetweenGeneratedMembers(string suffix, string operation)
    {
        var source = Model + $$"""

            public static partial class Queries
            {
                [ZenPlan]
                public static void DefineSearch(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.TenantId){{operation}};

                [ZenPlan]
                public static void DefineSearch{{suffix}}(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.TenantId);
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var result, out var diagnostics,
            TestContext.Current.CancellationToken);
        Compiler.Clean(result);
        Assert.Equal("ZPRD0011", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void RejectsNullableEntitySelectorsBeforeEmittingFallbackFields()
    {
        const string source = """
            using ZenPredicator;
            [ZenEntity]
            public record Row(int TenantId, long Version);
            public record Request(int TenantId, long? Version);
            public static partial class Queries
            {
                [ZenPlan]
                public static void DefineFind(IQueryPlan<Row?, Request> plan) =>
                    plan.Equal(x => x!.TenantId, a => a.TenantId)
                        .EqualIfSpecified(x => x!.Version, a => a.Version);
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var result, out var diagnostics,
            TestContext.Current.CancellationToken);
        Compiler.Clean(result);
        Assert.Equal("ZPRD0011", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void UnsupportedOptionalTypesUseFluentBinding()
    {
        const string source = """
            using ZenPredicator;
            [ZenEntity]
            public record Row(int TenantId, long Version);
            public record Request(int TenantId, long? Version);
            public static class LocalExtensions
            {
                public static Filter<Row> Equal(this Filter<Row> filter, FieldRef<Row, int> field, int value) =>
                    throw new System.InvalidOperationException();
            }
            public static partial class Queries
            {
                [ZenPlan(Dialects = SqlDialectFlags.Sqlite)]
                public static void DefineFind(IQueryPlan<Row, Request> plan) =>
                    plan.Equal(x => x.TenantId, a => a.TenantId).EqualIfSpecified(x => x.Version, a => a.Version);
                public static SqlPredicateResult Run(long? input, SqlDialect dialect) => Find(new Request(3, input), dialect);
            }
            """;
        var run = Compiler.CompileQuery<Func<long?, SqlDialect, SqlPredicateResult>>(source);
        Assert.Single(run(null, SqlDialect.Sqlite).Parameters);
        Assert.Equal(long.MaxValue, run(long.MaxValue, SqlDialect.Sqlite).Parameters[1].Value);
        Assert.Throws<ZenPredicatorTranslationException>(() => run(1, SqlDialect.PostgreSql));
    }
}
