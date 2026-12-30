using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using VerifyXunit;

namespace ZenPredicator.SourceGenerator.Tests;

public class GeneratorTests
{
    private const string Queries = """
        using ZenPredicator;
        namespace Shop;
        [ZenEntity]
        public record Customer(int Id, [property: ZenColumn("nick]\"`")] string? Name);
        public static partial class Queries
        {
            [ZenPredicate(typeof(Customer))]
            public static partial CompiledPredicate<Customer, (int Id, string? Name)> ByIdAndName();
        }
        """;

    [Fact]
    public void NoPlanWithoutDeclarations()
    {
        var driver = Compiler.Driver().RunGenerators(Compiler.Create("class Unrelated { }"), TestContext.Current.CancellationToken);
        Assert.Empty(driver.GetRunResult().GeneratedTrees);
    }

    [Fact]
    public void ReportsCollisionsWithoutLosingUnrelatedOutput()
    {
        const string source = """
            using ZenPredicator;
            public class A { [ZenEntity] public record Order(int Id); }
            public class B { [ZenEntity] public record Order(string Code); }
            [ZenEntity] public record Row(int Id);
            [ZenPredicate(typeof(Row))]
            public static partial class Queries
            {
                public static partial CompiledPredicate<Row, Row> Find();
                public static partial CompiledPredicate<Row, Row> Find(int value);
            }
            """;
        var result = Compiler.Driver().RunGenerators(Compiler.Create(source), TestContext.Current.CancellationToken).GetRunResult();
        Assert.Equal(["ZPRD0009", "ZPRD0009", "ZPRD0011", "ZPRD0011"], result.Diagnostics.Select(d => d.Id).Order());
        Assert.Contains(result.GeneratedTrees, t => t.FilePath.EndsWith("RowFields.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SnapshotsCompilerOutput()
    {
        var driver = Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(Queries), out var output,
            out _, TestContext.Current.CancellationToken);
        Compiler.Clean(output);
        var sources = driver.GetRunResult().GeneratedTrees.Where(t => !t.FilePath.EndsWith(".Plan.g.cs", StringComparison.Ordinal));
        await Verifier.Verify(string.Join("\n", sources.Select(t => t.ToString()))).DisableDiff();
    }

    [Fact]
    public void UnrelatedEditReusesEveryNamedStepAndModelEditsInvalidateSql()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var unrelated = CSharpSyntaxTree.ParseText("class Other { }", path: "Other.cs", cancellationToken: cancellation);
        const string consumer = Queries + """

            public sealed record SearchArgs(int Id, string? Keyword);
            public static partial class Queries
            {
                [ZenPlan]
                public static void DefineByKey(IQueryPlan<Customer, SearchArgs> plan) =>
                    plan.Equal(x => x.Id, a => a.Id).ContainsIfSpecified(x => x.Name, a => a.Keyword);
            }
            """;
        var input = Compiler.Create(consumer).AddSyntaxTrees(unrelated);
        var driver = Compiler.Driver().RunGenerators(input, cancellation);
        var changed = input.ReplaceSyntaxTree(unrelated, CSharpSyntaxTree.ParseText("class Changed { }", path: "Other.cs", cancellationToken: cancellation));
        driver = driver.RunGenerators(changed, cancellation);
        var result = Assert.Single(driver.GetRunResult().Results);
        var tracked = result.TrackedSteps.Where(s => s.Key.StartsWith("ZenPredicator.", StringComparison.Ordinal)).ToArray();
        Assert.Contains(tracked, s => s.Key == "ZenPredicator.Entities");
        Assert.Contains(tracked, s => s.Key == "ZenPredicator.Predicates");
        Assert.Contains(tracked, s => s.Key == "ZenPredicator.Definitions");
        Assert.Contains(tracked, s => s.Key == "ZenPredicator.Plan");
        Assert.All(tracked.SelectMany(s => s.Value).SelectMany(s => s.Outputs),
            step => Assert.True(step.Reason is IncrementalStepRunReason.Unchanged or IncrementalStepRunReason.Cached));
        var replacement = CSharpSyntaxTree.ParseText(consumer.Replace("nick", "first", StringComparison.Ordinal),
            path: "Consumer.cs", cancellationToken: cancellation);
        var renamed = changed.ReplaceSyntaxTree(changed.SyntaxTrees.First(), replacement);
        var updated = driver.RunGenerators(renamed, cancellation).GetRunResult();
        Assert.All(updated.GeneratedTrees, t => Assert.Contains("first", t.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public void MapsPropertiesNamedLikeGeneratedMembers()
    {
        const string source = """
            using ZenPredicator;
            [ZenEntity]
            public record Row(int Instance, int __Mapping, int CreateMap, int CreateMap_, int RowFields);
            public static class Search
            {
                public static SqlPredicateResult Query() => Filter.For<Row>()
                    .Equal(RowFields.Instance, 1).Equal(RowFields.__Mapping, 2)
                    .Equal(RowFields.CreateMap__, 3).Equal(RowFields.CreateMap_, 4)
                    .Equal(RowFields.RowFields_, 5).ToSql(SqlDialect.Sqlite, RowFields.CreateMap());
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var output, out _, TestContext.Current.CancellationToken);
        Compiler.Clean(output);
    }

    [Fact]
    public void GeneratesExternalModelsAndInheritedScalarsWithoutSql()
    {
        const string source = """
            using ZenPredicator;
            [assembly: ZenEntity(typeof(Shop.Order))]
            namespace Shop;
            public record Stamp(int Id)
            {
                public int TenantId { get; init; }
                public int Region { get; init; }
            }
            public record Address(string Street);
            public record Order(string Name, Address Destination, int? @class) : Stamp(2)
            {
                public new static int TenantId => 0;
                public new string Region = "north";
            }
            public static class Search
            {
                public static Filter<Order> Query() => Filter.For<Order>()
                    .Equal(OrderFields.Id, 2)
                    .Contains(OrderFields.Name, "x")
                    .IsNull(OrderFields.@class);
            }
            """;
        var driver = Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source, sql: false), out var output, out _, TestContext.Current.CancellationToken);
        Compiler.Clean(output);
        var generated = Assert.Single(driver.GetRunResult().GeneratedTrees.Where(t => t.FilePath.EndsWith("OrderFields.g.cs", StringComparison.Ordinal)));
        Assert.DoesNotContain("Destination", generated.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("TenantId", generated.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Region", generated.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("CreateMap", generated.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void RequestedNpgsqlBindingWithoutDriverKeepsTheGenericCommandPath()
    {
        const string source = """
            using ZenPredicator;
            public record Row(int TenantId, int Id);
            public static partial class Queries
            {
                [ZenPredicate(typeof(Row))]
                [ZenNpgsqlBinding]
                public static partial CompiledPredicate<Row, (int TenantId, int Id)> Find();

                public static void Bind(System.Data.IDbCommand command) =>
                    FindParameters.Prepare(command, SqlDialectKind.Sqlite).Bind((1, 7));

                public static void BindValue(System.Data.IDbCommand command) =>
                    FindParameters.PrepareValue(command, SqlDialectKind.Sqlite).Bind((1, 7));
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var output, out var errors,
            TestContext.Current.CancellationToken);
        Assert.Empty(errors);
        Compiler.Clean(output);
    }

    [Fact]
    public void GeneratesQuotedStatementAndTypedBindingsWithoutDapper()
    {
        const string source = """
            using ZenPredicator;
            public record Row(int Id, [property: ZenColumn("a]b")] int? Count, string? Text);
            public class Page
            {
                public int Limit { get; init; }
            }
            public sealed class Request : Page
            {
                public (int Min, int Max) Count { get; init; }
                public string?[] Text { get; init; } = [];
                public new static int Limit => 1;
            }
            public static partial class Queries
            {
                [ZenQuery(typeof(Row), "T]b", nameof(Row.Id), Schema = "shop", Take = "Limit", Dialects = SqlDialectFlags.SqlServer)]
                [ZenWhere(nameof(Row.Count), ZenOperator.Between)]
                [ZenWhere(nameof(Row.Text), ZenOperator.In)]
                [ZenOrderBy(nameof(Row.Id))]
                public static partial CompiledQuery<Row, Request> Find();
            }
            """;
        var driver = Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var output,
            out var errors, TestContext.Current.CancellationToken);
        Assert.Empty(errors);
        Compiler.Clean(output);
        var plan = driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith(".Plan.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("SELECT [Id] FROM [shop].[T]]b] WHERE [a]]b] BETWEEN @zp0 AND @zp1", plan, StringComparison.Ordinal);
        Assert.Contains("OPENJSON(@zp2)", plan, StringComparison.Ordinal);
        Assert.Contains("@zp3 = 1", plan, StringComparison.Ordinal);
        Assert.Contains("ORDER BY [Id] ASC OFFSET 0 ROWS FETCH NEXT (CASE WHEN @zp4", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgreSQL", plan, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Id\", Take=\"Limit\")]", "int Id, int Limit")]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Id\", \"Id\")]", "int Id, int? Count")]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Missing\")]", "int Id, int? Count")]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Id\")][ZenWhere(\"Id\", ZenOperator.Contains)]", "int Id, int? Count")]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Id\")][ZenWhere(\"Count\", ZenOperator.In)]", "int Id, int[] Count")]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Id\")][ZenWhere(\"Count\", ZenOperator.Between)]", "int Id, (int, long) Count")]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Id\")][ZenWhere(\"Unknown\", ZenOperator.Equal)]", "int Id, int? Count")]
    [InlineData("[ZenQuery(typeof(Row), \"R\", \"Id\")][ZenPredicate(typeof(Row))]", "int Id, int? Count")]
    public void RejectsAmbiguousOrUnboundQueryMembers(string attributes, string arguments)
    {
        var source = $$"""
            using ZenPredicator;
            public record Row(int Id, int? Count);
            public static partial class Queries
            {
                {{attributes}}
                public static partial CompiledQuery<Row, ({{arguments}})> Find();
            }
            """;
        var result = Compiler.Driver().RunGenerators(Compiler.Create(source), TestContext.Current.CancellationToken).GetRunResult();
        Assert.Equal("ZPRD0011", Assert.Single(result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("public class Outer { [ZenEntity] private record Hidden(int Id); }", "ZPRD0009")]
    [InlineData("[ZenEntity] public record Row([property: ZenColumn(\"bad\\0name\")] int Id);", "ZPRD0008")]
    [InlineData("[ZenEntity] public record Row([property: ZenColumn(\"あいうえおかきくけこさしすせそたちつてとなに\")] int Id);", "ZPRD0008")]
    [InlineData("public record Row(System.DateTimeOffset Stamp); public static partial class Q { [ZenQuery(typeof(Row), \"R\", \"Stamp\")] [ZenOrderBy(\"Stamp\")] public static partial CompiledQuery<Row, Row> ByTime(); }", "ZPRD0011")]
    [InlineData("public record Row(System.DateTimeOffset Stamp); public record Range((System.DateTimeOffset From, System.DateTimeOffset To) Stamp); public static partial class Q { [ZenPredicate(typeof(Row))] [ZenWhere(\"Stamp\", ZenOperator.Between)] public static partial CompiledPredicate<Row, Range> ByTime(); }", "ZPRD0011")]
    [InlineData("""
        public record Row(int Id, int TenantId);
        public interface IA { int TenantId { get; } }
        public interface IB { int TenantId { get; } }
        public interface IArgs : IA, IB { int Id { get; } }
        public static partial class Q
        {
            [ZenPredicate(typeof(Row))]
            public static partial CompiledPredicate<Row, IArgs> Find();
        }
        """, "ZPRD0011")]
    [InlineData("[ZenPredicate(typeof(int))] public static partial class Query { }", "ZPRD0011")]
    [InlineData("public record Row(int Id); [ZenPredicate(typeof(Row))] public static partial class Query { public static partial CompiledPredicate<Row,(int Id, string Bad)> ById(); }", "ZPRD0011")]
    public void RejectsInvalidDeclarations(string declaration, string id)
    {
        var driver = Compiler.Driver().RunGenerators(Compiler.Create("using ZenPredicator; " + declaration), TestContext.Current.CancellationToken);
        Assert.Equal(id, Assert.Single(driver.GetRunResult().Diagnostics).Id);
    }
}
