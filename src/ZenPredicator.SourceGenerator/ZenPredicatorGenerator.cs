using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ZenPredicator.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class ZenPredicatorGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var entities = context.SyntaxProvider.ForAttributeWithMetadataName("ZenPredicator.ZenEntityAttribute",
            static (node, _) => node is TypeDeclarationSyntax or CompilationUnitSyntax,
            static (ctx, token) => new EquatableArray<Input>(ModelReader.Entities(ctx, token)))
            .WithTrackingName("ZenPredicator.Entities");

        var predicates = context.SyntaxProvider.ForAttributeWithMetadataName("ZenPredicator.ZenPredicateAttribute",
            static (node, _) => node is MethodDeclarationSyntax or ClassDeclarationSyntax,
            static (ctx, token) => new EquatableArray<Input>(ModelReader.Predicates(ctx, token)))
            .WithTrackingName("ZenPredicator.Predicates");

        var statements = context.SyntaxProvider.ForAttributeWithMetadataName("ZenPredicator.ZenQueryAttribute",
            static (node, _) => node is MethodDeclarationSyntax,
            static (ctx, token) => new EquatableArray<Input>(ModelReader.Predicates(ctx, token)))
            .WithTrackingName("ZenPredicator.Statements");

        var definitions = context.SyntaxProvider.ForAttributeWithMetadataName("ZenPredicator.ZenPlanAttribute",
            static (node, _) => node is MethodDeclarationSyntax,
            static (ctx, token) => new EquatableArray<Input>([ModelReader.Definition(ctx, token)]))
            .WithTrackingName("ZenPredicator.Definitions");

        var fields = Emit(entities, "ZenPredicator.Fields");
        var queries = Emit(predicates, "ZenPredicator.Queries");
        var statementsOutput = Emit(statements, "ZenPredicator.Select");
        var predicatesAndFields = fields.Combine(queries).WithTrackingName("ZenPredicator.PredicatesAndFields");
        var definitionsOutput = Emit(definitions, "ZenPredicator.CompiledPlans");
        var plan = predicatesAndFields.Combine(statementsOutput.Combine(definitionsOutput)).WithTrackingName("ZenPredicator.Plan");
        context.RegisterSourceOutput(plan, static (ctx, inputs) =>
        {
            var outputs = inputs.Left.Left.Items.Concat(inputs.Left.Right.Items).Concat(inputs.Right.Left.Items).Concat(inputs.Right.Right.Items)
                .Distinct().OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
            foreach (var output in outputs)
            {
                ctx.CancellationToken.ThrowIfCancellationRequested();
                if (output.Error is { } error)
                    ctx.ReportDiagnostic(error.Diagnostic());
                else
                    ctx.AddSource(output.Name + ".g.cs", output.Source);
            }
            if (outputs.Length > 0)
                ctx.AddSource("ZenPredicator.Plan.g.cs", Emitter.Plan(outputs));
        });
    }

    private static IncrementalValueProvider<EquatableArray<Output>> Emit(IncrementalValuesProvider<EquatableArray<Input>> source, string name) =>
        source.SelectMany(static (batch, _) => batch.Items).WithTrackingName(name + ".Input")
            .Select(static (input, _) => Emitter.Emit(input)).WithTrackingName(name + ".Emit")
            .Collect().WithTrackingName(name + ".Collect")
            .Select(static (items, _) => new EquatableArray<Output>(items)).WithTrackingName(name);
}
