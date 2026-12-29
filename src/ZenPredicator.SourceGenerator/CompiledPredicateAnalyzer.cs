using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ZenPredicator.SourceGenerator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CompiledPredicateAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rules.CompilePredicate];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterOperationAction(static context =>
        {
            if (context.Operation is IInvocationOperation { TargetMethod.Name: "ToSql", Parent: IVariableInitializerOperation } call &&
                context.ContainingSymbol is IMethodSymbol owner && CompiledPredicateMatch.Match(owner, call) is { } plan)
                context.ReportDiagnostic(Diagnostic.Create(Rules.CompilePredicate, plan.Location));
        }, OperationKind.Invocation);
    }
}
