using System.Collections.Immutable;
using System.Data;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Data.Sqlite;
using ZenPredicator.CodeFixes;

namespace ZenPredicator.SourceGenerator.Tests;

public class CompiledPredicateFixTests
{
    private static Task<ImmutableArray<Diagnostic>> Analyze(Compilation compilation, bool enable = true)
    {
        if (enable)
        {
            var diagnostics = compilation.Options.SpecificDiagnosticOptions.SetItem("ZPRD0012", ReportDiagnostic.Info);
            compilation = compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(diagnostics));
        }
        return compilation.WithAnalyzers([new CompiledPredicateAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }

    private const string Source = """
        using System.Data;
        using ZenPredicator;
        public abstract record Tenant([property: ZenColumn("tenant")] int TenantId);
        [ZenEntity]
        public sealed record Row(int TenantId, int Status, string? Note) : Tenant(TenantId);
        """ + "\n" + Consumer;

    private const string Consumer = """
        public sealed class Request(string text)
        {
            private int next;
            public int Id => ++next;
            public int State => text is "fail" ? throw new System.ArithmeticException() : ++next;
            public string Term => ++next == 3 ? text : throw new System.InvalidOperationException();
        }
        public static class Queries
        {
            public static string Run(IDbCommand command, string text) => Search(command, new Request(text));

            private static string Search(IDbCommand command, Request input)
            {
                var result = Filter.For<Row>()
                    .Equal(RowFields.TenantId, input.Id)
                    .NotEqual(RowFields.Status, input.State)
                    .Contains(RowFields.Note, input.Term)
                    .ToSql(SqlDialect.Sqlite, RowFields.CreateMap());
                result.ApplyTo(command);
                return result.Text;
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreservesTheStringResultAndReadsArgumentsOnce(bool shadow)
    {
        var originalSource = shadow
            ? Source.Replace("public sealed record Row", "internal sealed record Row", StringComparison.Ordinal)
                .Replace("public abstract record Tenant", "internal abstract record Tenant", StringComparison.Ordinal)
                .Replace("Search(IDbCommand command", "Search(IDbCommand SearchPlan", StringComparison.Ordinal)
                .Replace("result.ApplyTo(command)", "result.ApplyTo(command: SearchPlan)", StringComparison.Ordinal) + """

                namespace Other { [ZenEntity] internal record Row(int TenantId, int Status, string? Note); }
                internal class SqlDialectKind { }
                internal class ZenOperator { }
                """
            : Source;
        var source = await Extract(originalSource);
        var before = Compiler.CompileQuery<Func<IDbCommand, string, string>>(originalSource);
        var after = Compiler.CompileQuery<Func<IDbCommand, string, string>>(source);
        using var original = new SqliteCommand();
        using var command = new SqliteCommand();
        Assert.Equal(before(original, "%_"), after(command, "%_"));
        using var next = new SqliteCommand();
        after(next, "later");
        Assert.Equal("%later%", next.Parameters[2].Value);
        Assert.Equal(original.Parameters.Cast<SqliteParameter>().Select(p => (p.ParameterName, p.Value)),
            command.Parameters.Cast<SqliteParameter>().Select(p => (p.ParameterName, p.Value)));
        foreach (var apply in new[] { before, after })
        {
            using var untouched = new SqliteCommand();
            Assert.Throws<ArgumentNullException>("value", () => apply(untouched, null!));
            Assert.Throws<ArgumentNullException>("value", () => apply(null!, null!));
            Assert.Throws<ArgumentNullException>("command", () => apply(null!, "x"));
            Assert.Throws<ArithmeticException>(() => apply(untouched, "fail"));
            Assert.Empty(untouched.Parameters);
        }
    }

    [Theory]
    [InlineData(".NotEqual(RowFields.Name, name)")]
    [InlineData(".Equal(RowFields.Id, id)")]
    [InlineData(".NotEqual(RowFields.Id, id).Equal(RowFields.Key, key)")]
    [InlineData(".Equal(RowFields.Key, key).Equal(RowFields.Id, id).Equal(RowFields.Active, active).Equal(RowFields.Name, name)")]
    [InlineData(".Equal(RowFields.Level, id).NotEqual(RowFields.Name, name)")]
    public async Task ExtractsTypedChainsInSourceOrder(string chain)
    {
        var input = $$"""
            using System.Data;
            using ZenPredicator;
            [ZenEntity] public record Row(int Id, long Key, bool Active, string Name, int? Level);
            public static class Queries
            {
                public static string Run(IDbCommand command, int id, long key, bool active, string name)
                {
                    var sql = Filter.For<Row>(){{chain}}.ToSql(SqlDialect.Sqlite);
                    sql.ApplyTo(command);
                    return sql.Text;
                }
            }
            """;
        var edited = await Extract(input);
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        long[] Read(string source, string? name)
        {
            using var command = connection.CreateCommand();
            var run = Compiler.CompileQuery<Func<IDbCommand, int, long, bool, string, string>>(source);
            var text = run(command, 7, 9000000000L, true, name!);
            command.CommandText = $"""
                WITH rows(Id, Key, Active, Name, Level) AS
                    (VALUES (7, 9000000000, 1, 'A', NULL), (8, 9000000000, 1, 'B', 7), (7, 3, 0, 'B', 7))
                SELECT Key FROM rows WHERE {text} ORDER BY Key
                """;
            using var reader = command.ExecuteReader();
            var results = new List<long>();
            while (reader.Read()) results.Add(reader.GetInt64(0));
            return results.ToArray();
        }
        Assert.Equal(Read(input, "A"), Read(edited, "A"));
        if (chain == ".NotEqual(RowFields.Name, name)")
            Assert.Equal(Read(input, null), Read(edited, null));
    }

    private static async Task<string> Extract(string originalSource)
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Consumer", LanguageNames.CSharp)
            .WithMetadataReferences(Compiler.References)
            .WithCompilationOptions(Compiler.Options);
        var document = project.AddDocument("Query.cs", SourceText.From(originalSource));
        var driver = Compiler.Driver().RunGenerators((await document.Project.GetCompilationAsync(cancellation))!, cancellation);
        foreach (var tree in driver.GetRunResult().GeneratedTrees)
            document = document.Project.AddDocument(Path.GetFileName(tree.FilePath), tree.GetText(cancellation),
                filePath: tree.FilePath).Project.GetDocument(document.Id)!;
        var compilation = (await document.Project.GetCompilationAsync(cancellation))!;
        Compiler.Clean(compilation);
        Assert.Empty(await Analyze(compilation, enable: false));
        var diagnostic = Assert.Single(await Analyze(compilation));
        Assert.Equal("ZPRD0012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
        var actions = new List<CodeAction>();
        await new CompiledPredicateCodeFixProvider().RegisterCodeFixesAsync(
            new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), cancellation));
        var operations = await Assert.Single(actions).GetOperationsAsync(cancellation);
        var edited = Assert.Single(operations.OfType<ApplyChangesOperation>()).ChangedSolution.GetDocument(document.Id)!;
        var source = (await edited.GetTextAsync(cancellation)).ToString();
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(Compiler.Create(source), out var updated, out _, cancellation);
        Assert.Empty(await Analyze(updated));
        return source;
    }

    [Theory]
    [InlineData("RowFields.Status, input.State", "RowFields.TenantId, input.State")]
    [InlineData("RowFields.CreateMap()", "new EntityMapBuilder<Row>().UseSnakeCase().Build()")]
    [InlineData("input.Id", "input.Id + 1")]
    [InlineData("input.State", "input.State > 0 ? 1 : 2")]
    [InlineData("RowFields.Status, input.State", "value: input.State, field: RowFields.Status")]
    [InlineData("input.Term)", "input.Term, StringMatchOptions.TrimInput)")]
    [InlineData("return result.Text;", "return result.WhereClause;")]
    [InlineData("public static string Run", "private const int SearchPlan = 0; public static string Run")]
    [InlineData("public static string Run", "static Queries() { } public static string Run")]
    [InlineData("class Queries", "class SearchPlanParameters")]
    public async Task LeavesUnprovenInputsAndConsumersUnchanged(string fragment, string replacement)
    {
        var input = Compiler.Create(Source.Replace(fragment, replacement, StringComparison.Ordinal));
        Compiler.Driver().RunGeneratorsAndUpdateCompilation(input, out var compilation, out _, TestContext.Current.CancellationToken);
        Compiler.Clean(compilation);
        Assert.Empty(await Analyze(compilation));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RejectsCustomFieldsThatOverrideTheTenantColumn(bool nested, bool referenced)
    {
        var domain = $$"""
            using ZenPredicator;
            namespace Shop;
            [ZenEntity]
            public record Row(int TenantId, int Status, string? Note);
            {{(nested ? "public static class Custom {" : "")}}
            public static class RowFields
            {
                public static readonly FieldRef<Row, int> TenantId = FieldRef<Row, int>.Create(x => x.TenantId, false, columnName: "other_tenant");
                public static readonly FieldRef<Row, int> Status = FieldRef<Row, int>.Create(x => x.Status, false, columnName: "Status");
                public static readonly FieldRef<Row, string?> Note = FieldRef<Row, string?>.Create(x => x.Note, true, columnName: "Note");
                public static EntityMap<Row> CreateMap() => new EntityMapBuilder<Row>().Column(TenantId, "other_tenant").Build();
            }
            {{(nested ? "}" : "")}}
            """;
        var source = $"using Row = Shop.Row;\nusing RowFields = Shop.{(nested ? "Custom." : "")}RowFields;\n" +
            "using System.Data;\nusing ZenPredicator;\nnamespace Consumer;\n" + Consumer;
        var input = Compiler.Create(source);
        var cancellation = TestContext.Current.CancellationToken;
        if (referenced)
        {
            var external = Compiler.Create(domain).WithAssemblyName("Domain");
            using var buffer = new MemoryStream();
            Assert.True(external.Emit(buffer, cancellationToken: cancellation).Success);
            input = input.AddReferences(MetadataReference.CreateFromImage(buffer.ToArray()));
        }
        else
            input = input.AddSyntaxTrees(CSharpSyntaxTree.ParseText(domain, path: "RowFields.cs", cancellationToken: cancellation));
        Compilation output = input;
        if (nested) Compiler.Driver().RunGeneratorsAndUpdateCompilation(input, out output, out _, cancellation);
        Compiler.Clean(output);
        Assert.Empty(await Analyze(output));
    }
}
