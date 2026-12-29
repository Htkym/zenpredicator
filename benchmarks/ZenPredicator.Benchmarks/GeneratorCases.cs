using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using ZenPredicator.SourceGenerator;

namespace ZenPredicator.Benchmarks;

internal static class GeneratorCases
{
    private const string Model = """
        using ZenPredicator;
        [ZenEntity]
        public record Invoice(int Id, int Tenant, [property: ZenColumn("state_a")] int Status);
        public static partial class Queries
        {
            [ZenPredicate(typeof(Invoice))]
            public static partial CompiledPredicate<Invoice,(int Tenant, int Status)> ByTenant();
        }
        """;

    public static int Run(bool measure)
    {
        string[] dependencies = ["System.Private.CoreLib", "System.Runtime", "System.Linq.Expressions", "netstandard",
            "System.Data.Common", "ZenPredicator.Abstractions", "ZenPredicator", "ZenPredicator.Sql"];
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => dependencies.Contains(Path.GetFileNameWithoutExtension(path)))
            .Select(path => MetadataReference.CreateFromFile(path));
        var model = CSharpSyntaxTree.ParseText(Model, path: "Invoice.cs");
        var other = CSharpSyntaxTree.ParseText("class A {}", path: "Other.cs");
        var initial = CSharpCompilation.Create("Invoices", [model, other], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var unrelated = initial.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText("class B {}", path: "Other.cs"));
        var renamed = initial.ReplaceSyntaxTree(model, CSharpSyntaxTree.ParseText(
            Model.Replace("state_a", "state_b", StringComparison.Ordinal), path: "Invoice.cs"));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ZenPredicatorGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(initial, out var output, out var diagnostics);
        Data.Ensure(diagnostics.IsEmpty && !output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error));

        Workload Edit(CSharpCompilation updated, string name)
        {
            int iteration = 0;
            var current = driver;
            return Workload.Create("P16-generator", name,
                _ => current = current.RunGenerators(++iteration % 2 == 0 ? initial : updated),
                (_, run) =>
                {
                    var result = run.GetRunResult();
                    string expected = updated == renamed && iteration % 2 != 0 ? "state_b" : "state_a";
                    Data.Ensure(result.Diagnostics.IsEmpty && result.GeneratedTrees.Length == 3 &&
                        result.GeneratedTrees.All(tree => tree.ToString().Contains(expected, StringComparison.Ordinal)));
                });
        }
        return Program.CheckAndRun([Edit(unrelated, "Unrelated"), Edit(renamed, "Column")], measure);
    }
}
