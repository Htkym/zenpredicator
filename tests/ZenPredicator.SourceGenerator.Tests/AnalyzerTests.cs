using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;
using ZenPredicator.CodeFixes;

namespace ZenPredicator.SourceGenerator.Tests;

public class AnalyzerTests
{
    private const string Entity = """
        using ZenPredicator;
        namespace Shop;
        [ZenEntity]
        public record Order(int Id, string? Name);
        """;

    [Fact]
    public async Task ReportsUnsafeInputsAndSuggestsGeneratedFields()
    {
        var source = Entity + """

            public class Search
            {
                public static void Query(string input)
                {
                    var f = Filter.For<Order>();
                    f.Equal(x => x.Id * 2, 4);
                    var raw = f.RawSql("Id = {0}", 4);
                    raw.ToExpression();
                    f.RawSql($"Id = {input}");
                    Filter.For<Order>().EqualIfSpecified(OrderFields.Name, input).ToExpression();
                    f.Equal(OrderFields.Id, 2).Equal(OrderFields.Name, input).OrEqual(OrderFields.Id, 3);
                    f.Contains(OrderFields.Name, input, StringMatchOptions.TrimColumn | StringMatchOptions.TrimInput);
                    f.In(OrderFields.Id, []);
                    f.Equal(x => x.Id, 8).ToExpression();
                }
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source, sql: false), out var compilation, out _, TestContext.Current.CancellationToken);
        Compiler.Clean(compilation);
        var issues = await Compiler.Analyze(compilation);
        Assert.Equal(["ZPRD0001", "ZPRD0002", "ZPRD0003", "ZPRD0004", "ZPRD0005", "ZPRD0006", "ZPRD0007", "ZPRD0010"],
            issues.OrderBy(d => d.Id, StringComparer.Ordinal).Select(d => d.Id));
    }

    [Fact]
    public async Task FlagsAnEmptyStandaloneOrFrozenSetBeforeItMatchesAllRows()
    {
        var source = Entity + """

            public static class Filters
            {
                public static void Exclude(int[] ids)
                {
                    OrderFields.Id.NotIn(System.Array.Empty<int>());
                    OrderFields.Id.NotIn(FrozenValues.Create<int>([]));
                    OrderFields.Id.NotIn(FrozenValues.Create(ids));
                }
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var compilation, out _, TestContext.Current.CancellationToken);
        Compiler.Clean(compilation);
        var issues = await Compiler.Analyze(compilation);
        Assert.Equal(["ZPRD0007", "ZPRD0007"], issues.Select(d => d.Id));
    }

    [Fact]
    public async Task HandlesNestedMembersAndNonliteralInputs()
    {
        const string source = """
            using System.Collections.Generic;
            using ZenPredicator;
            public record Location(string City);
            public record Customer(Location Home, int Id);
            public static class Search
            {
                public static void Query(List<int> ids, StringMatchOptions flags)
                {
                    var f = Filter.For<Customer>();
                    var filter = f.Contains(x => x.Home.City, "York", flags)
                        .OrGroup(g => g.In(x => x.Id, ids))
                        .StartsWith(x => x.Home.City, "N", StringMatchOptions.TrimInput);
                    ScopedFilter<Customer>.Create(filter).ToExpression();
                    f.RawSql("id = {0}", 3);
                    f.In(x => x.Id, [1, 2]);
                    f.Equal(x => x.Id, 0).OrEqual(x => x.Id, 1);
                    f.AndGroup(g => g.Equal(x => x.Id, 1).OrEqual(x => x.Id, 2));
                    f.Equal(x => x.Id, 2).AndGroupIf(false, g => g.RawSql("id = {0}", 1)).ToExpression();
                }
            }
            """;
        var compilation = Compiler.Create(source);
        Compiler.Clean(compilation);
        Assert.Empty(await Compiler.Analyze(compilation));
    }

    [Fact]
    public async Task ChecksConstantColumnNamesAndPostgreSqlStringFlags()
    {
        var source = Entity + """

            public static class Search
            {
                public static void Find()
                {
                    new EntityMapBuilder<Order>().Column(OrderFields.Id, "bad\0id");
                    Filter.For<Order>().Contains(OrderFields.Name, "abc", StringMatchOptions.IgnoreCase).ToSql(SqlDialect.PostgreSql);
                    Filter.For<Order>().Contains(OrderFields.Name, "abc", StringMatchOptions.IgnoreCase).ToSql(SqlDialect.Sqlite);
                }
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var compilation, out _, TestContext.Current.CancellationToken);
        Compiler.Clean(compilation);
        Assert.Equal(["ZPRD0006", "ZPRD0008"], (await Compiler.Analyze(compilation)).Select(d => d.Id).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("f.Equal(OrderFields.Id, 1).OrEqual(OrderFields.Id, 2)", ".OrGroup(")]
    [InlineData("f.OrEqual(OrderFields.Id, 1).Equal(OrderFields.Id, 2)", ".AndGroup(")]
    [InlineData("f.And(f).Or(f)", ".OrGroup(f)")]
    [InlineData("f.And(f).Or(other: f)", ".OrGroup(group: f)")]
    public async Task GroupFixCompilesWithoutTheDiagnostic(string statement, string fragment)
    {
        var source = Entity + $$"""

            public static class Search
            {
                public static Filter<Order> Query(Filter<Order> f) => {{statement}};
            }
            """;
        Assert.Contains(fragment, await ApplyFix(source, "ZPRD0005"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".ToSql(SqlDialect.PostgreSql, OrderFields.CreateMap()).Text")]
    [InlineData(".ToExpression().Compile(true)(new Order(7, 1)).ToString()")]
    public async Task FieldFixPreservesTenantSelection(string operation)
    {
        var source = $$"""
            using ZenPredicator;
            [ZenEntity]
            public record Order(int TenantId, int Status);
            public static class Queries
            {
                public static string Run(int tenant) => Filter.For<Order>()
                    .Equal(selector: x => x.TenantId, value: tenant)
                    .Equal(OrderFields.Status, 1){{operation}};
            }
            """;
        var edited = await ApplyFix(source, "ZPRD0010");
        Assert.Contains("field: OrderFields.TenantId", edited, StringComparison.Ordinal);
        var before = Compiler.CompileQuery<Func<int, string>>(source);
        var after = Compiler.CompileQuery<Func<int, string>>(edited);
        Assert.Equal(before(7), after(7));
        Assert.Equal(before(8), after(8));
    }

    [Fact]
    public async Task SkipsFieldFixesThatCouldChangeTheMappedColumnOrPredicate()
    {
        const string source = """
            using ZenPredicator;
            [ZenEntity]
            public record Order(int TenantId, string Name);
            [ZenEntity]
            public record Account(int TenantId);
            public class Parent { public int TenantId => 8; }
            [ZenEntity]
            public class Child : Parent
            {
                private new int TenantId => 7;
                public static bool Match() => Filter.For<Child>().Equal(x => x.TenantId, 7)
                    .ToExpression().Compile(true)(new Child());
            }
            public record Row(int TenantId, int Id);
            public static class RowFields
            {
                public static readonly FieldRef<Row, int> TenantId = FieldRef<Row, int>.Create(x => x.Id, false);
            }
            public static class Queries
            {
                public static Filter<Account> Equal(this Filter<Account> f, FieldRef<Account, int> field, int value) => f;
                public static Filter<Order> Build(int tenant) => Filter.For<Order>().Equal(x => x.TenantId, tenant);
                public static void Run()
                {
                    var map = new EntityMapBuilder<Order>().UseSnakeCase().Build();
                    Filter.For<Order>().Equal(x => x.TenantId, 7).ToSql(SqlDialect.PostgreSql, map);
                    Filter.For<Order>().Equal(x => x.TenantId, 7).ToSql(SqlDialect.PostgreSql);
                    Filter.For<Order>().Contains(x => x.Name, "a").ToExpression();
                    Filter.For<Row>().Equal(x => x.TenantId, 7).ToExpression();
                    Filter.For<Account>().Equal(x => x.TenantId, 7).ToExpression();
                }
            }
            """;
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var compilation, out _, TestContext.Current.CancellationToken);
        Compiler.Clean(compilation);
        Assert.Empty(await Compiler.Analyze(compilation));
    }

    [Fact]
    public async Task InterpolatedSqlBecomesBoundParameters()
    {
        const string source = """
            using ZenPredicator;
            public record Row(int Id);
            public static class Queries
            {
                public static SqlPredicateResult Run(int id, string text) =>
                    Filter.For<Row>().RawSql($"id = {id} AND note = {text}").ToSql(SqlDialect.Sqlite);
            }
            """;
        var edited = await ApplyFix(source, "ZPRD0003");
        var run = Compiler.CompileQuery<Func<int, string, SqlPredicateResult>>(edited);
        var sql = run(7, "O'Brien");
        Assert.Equal("(id = @zp0 AND note = @zp1)", sql.Text);
        Assert.Equal(7, sql.Parameters[0].Value);
        Assert.Equal("O'Brien", sql.Parameters[1].Value);
    }

    [Theory]
    [InlineData("id = {id:D4}")]
    [InlineData("id = {id,4}")]
    [InlineData("id = '{id}'")]
    [InlineData("note = \\\"unit = {id} kg\\\"")]
    [InlineData("note = $$unit = {id} kg$$")]
    [InlineData("id = {id} AND note = {{0}}")]
    public async Task LeavesAmbiguousSqlForManualReview(string fragment)
    {
        var source = Entity + "class Q { object Run(int id) => Filter.For<Order>().RawSql($\"" + fragment + "\"); }";
        await ApplyFix(source, "ZPRD0003", expectFix: false);
    }

    private static async Task<string> ApplyFix(string source, string id, bool expectFix = true)
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Consumer", LanguageNames.CSharp)
            .WithMetadataReferences(Compiler.References)
            .WithCompilationOptions(Compiler.Options);
        var document = project.AddDocument("Query.cs", SourceText.From(source));
        var driver = Compiler.Driver().RunGenerators((await document.Project.GetCompilationAsync(cancellation))!, cancellation);
        foreach (var tree in driver.GetRunResult().GeneratedTrees)
            document = document.Project.AddDocument(Path.GetFileName(tree.FilePath), tree.GetText(cancellation),
                filePath: tree.FilePath).Project.GetDocument(document.Id)!;
        var compilation = (await document.Project.GetCompilationAsync(cancellation))!;
        Compiler.Clean(compilation);
        var diagnostic = Assert.Single(await Compiler.Analyze(compilation));
        Assert.Equal(id, diagnostic.Id);
        var actions = new List<CodeAction>();
        await new PredicateCodeFixProvider().RegisterCodeFixesAsync(
            new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), cancellation));
        if (!expectFix)
        {
            Assert.Empty(actions);
            return source;
        }
        var operations = await Assert.Single(actions).GetOperationsAsync(cancellation);
        var edited = Assert.Single(operations.OfType<ApplyChangesOperation>()).ChangedSolution.GetDocument(document.Id)!;
        var result = (await edited.Project.GetCompilationAsync(cancellation))!;
        Compiler.Clean(result);
        Assert.Empty(await Compiler.Analyze(result));
        return (await edited.GetTextAsync(cancellation)).ToString();
    }
}
