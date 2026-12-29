using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace ZenPredicator.SourceGenerator.Tests;

internal static class Compiler
{
    private static readonly HashSet<string> Assemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "System.Private.CoreLib", "System.Runtime", "netstandard", "System.Collections", "System.ComponentModel.Annotations",
        "System.Linq", "System.Linq.Expressions", "System.Data.Common", "ZenPredicator.Abstractions",
        "ZenPredicator", "ZenPredicator.Sql"
    };

    internal static readonly ImmutableArray<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Assemblies.Contains(Path.GetFileNameWithoutExtension(path)))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();

    internal static readonly CSharpCompilationOptions Options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        .WithNullableContextOptions(NullableContextOptions.Enable)
        .WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic> { ["ZPRD0004"] = ReportDiagnostic.Warn });

    internal static GeneratorDriver Driver() => CSharpGeneratorDriver.Create(
        [new ZenPredicatorGenerator().AsSourceGenerator()], driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, true));

    internal static CSharpCompilation Create(string source, bool sql = true) =>
        CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source, path: "Consumer.cs")],
            sql ? References : References.Where(r => !r.Display!.EndsWith(".Sql.dll", StringComparison.OrdinalIgnoreCase)), Options);

    internal static void Clean(Compilation compilation) =>
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error));

    internal static Task<ImmutableArray<Diagnostic>> Analyze(Compilation compilation) =>
        compilation.WithAnalyzers([new PredicateAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    internal static T CompileQuery<T>(string source) where T : Delegate
    {
        var cancellation = TestContext.Current.CancellationToken;
        Driver().RunGeneratorsAndUpdateCompilation(Create(source), out var compilation, out var diagnostics, cancellation);
        Assert.Empty(diagnostics);
        Clean(compilation);
        using var buffer = new MemoryStream();
        var result = compilation.Emit(buffer, cancellationToken: cancellation);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(buffer.ToArray()).GetType("Queries")!.GetMethod("Run")!.CreateDelegate<T>();
    }
}
