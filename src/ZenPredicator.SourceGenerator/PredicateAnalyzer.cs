using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ZenPredicator.SourceGenerator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PredicateAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => Rules.All;

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        var method = call.TargetMethod;
        if (method.ContainingNamespace is not { Name: "ZenPredicator", ContainingNamespace.IsGlobalNamespace: true })
            return;
        if (method.Name is "ToExpression" or "ToSql")
        {
            var source = Receiver(call);
            if (source?.Type is INamedTypeSymbol { Name: "Filter" or "ScopedFilter" } type)
            {
                source = Initializer(source, context);
                if (method.Name == "ToExpression" && Raw(source, context))
                    context.ReportDiagnostic(Diagnostic.Create(Rules.RawExpression, Name(call).GetLocation()));
                if (type.Name == "Filter" && OptionalOnly(source))
                    context.ReportDiagnostic(Diagnostic.Create(Rules.OptionalFilter, Name(call).GetLocation()));
            }
            return;
        }
        if (method.ContainingType.Name is not ("FilterExtensions" or "MembershipExtensions" or "Filter" or "EntityMapBuilder" or "EntityExpressionParser"))
            return;
        foreach (var arg in call.Arguments)
        {
            if (method.ContainingType.Name == "EntityMapBuilder" && method.Name is "Column" or "Table" &&
                arg.Parameter?.Type.SpecialType == SpecialType.System_String &&
                arg.Value.ConstantValue is { HasValue: true, Value: string column } && !ModelReader.ValidIdentifier(column, 63))
                context.ReportDiagnostic(Diagnostic.Create(Rules.Identifier, arg.Syntax.GetLocation(), column));
            if (arg.Parameter?.Name == "selector")
                Selector(context, arg.Value);
            if (method.Name == "RawSql" && arg.Parameter?.Name == "fragment" && arg.Value.Syntax is InterpolatedStringExpressionSyntax)
                context.ReportDiagnostic(Diagnostic.Create(Rules.Interpolation, arg.Value.Syntax.GetLocation()));
            if (arg.Parameter?.Type.Name == "StringMatchOptions" && arg.Value.ConstantValue is { HasValue: true, Value: int flags } &&
                ((flags & 4) != 0 || ((flags & 1) != 0 && !PostgreSql(call))))
                context.ReportDiagnostic(Diagnostic.Create(Rules.Transformation, arg.Value.Syntax.GetLocation()));
            if (method.Name is "In" or "NotIn" or "OrIn" or "OrNotIn" && arg.Parameter?.Name == "values" && Empty(arg.Value))
                context.ReportDiagnostic(Diagnostic.Create(Rules.EmptyCollection, arg.Syntax.GetLocation(), method.Name));
        }
        if (Receiver(call) is IInvocationOperation prior && Logical(method) && Logical(prior.TargetMethod) &&
            method.Name.StartsWith("Or", StringComparison.Ordinal) != prior.TargetMethod.Name.StartsWith("Or", StringComparison.Ordinal) &&
            Receiver(prior) is { } receiver && !StartsEmpty(Initializer(receiver, context)))
            context.ReportDiagnostic(Diagnostic.Create(Rules.MixedLogic, Name(call).GetLocation(), method.Name));
    }

    private static SyntaxNode Name(IInvocationOperation call) =>
        call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } ? member.Name : call.Syntax;

    private static IOperation? Receiver(IInvocationOperation call) =>
        call.Instance ?? (call.TargetMethod.IsExtensionMethod && !call.Arguments.IsEmpty ? call.Arguments[0].Value : null);

    private static bool Logical(IMethodSymbol method) =>
        method.ContainingType.Name == "FilterExtensions" && method.ReturnType.Name == "Filter" ||
        method.ContainingType.Name == "Filter" && method.Name is "And" or "Or";

    private static bool StartsEmpty(IOperation receiver)
    {
        if (receiver is IInvocationOperation { TargetMethod.Name: "For", TargetMethod.ContainingType.Name: "Filter" }
            or IPropertyReferenceOperation { Property.Name: "Empty", Property.ContainingType.Name: "Filter" })
            return true;
        if (receiver is IParameterReferenceOperation parameter)
            for (var op = receiver.Parent; op != null; op = op.Parent)
                if (op is IAnonymousFunctionOperation { Parent.Parent.Parent: IInvocationOperation group } lambda &&
                    SymbolEqualityComparer.Default.Equals(parameter.Parameter.ContainingSymbol, lambda.Symbol))
                    return group.TargetMethod.ContainingType.Name == "Filter" &&
                        group.TargetMethod.Name is "AndGroup" or "OrGroup" or "AndGroupIf" or "OrGroupIf";
        return false;
    }

    private static IOperation Initializer(IOperation op, OperationAnalysisContext context)
    {
        if (op is not ILocalReferenceOperation local ||
            local.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken) is not
                VariableDeclaratorSyntax { Initializer.Value: { } value } declaration ||
            value.Span.End >= op.Syntax.SpanStart || value.SyntaxTree != op.Syntax.SyntaxTree ||
            declaration.FirstAncestorOrSelf<BlockSyntax>() is not { } block)
            return op;

        foreach (var node in block.DescendantNodes())
        {
            if (node.SpanStart >= op.Syntax.SpanStart)
                break;
            if (node.SpanStart > value.Span.End && node is AssignmentExpressionSyntax { Left: IdentifierNameSyntax assigned }
                && assigned.Identifier.ValueText == local.Local.Name)
                return op;
        }
        return op.SemanticModel?.GetOperation(value, context.CancellationToken) ?? op;
    }

    private static bool Raw(IOperation source, OperationAnalysisContext context)
    {
        var pending = new Stack<IOperation>();
        HashSet<ILocalSymbol>? visited = null;
        pending.Push(source);
        while (pending.Count > 0)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var operation = pending.Pop();
            if (operation is IInvocationOperation { TargetMethod.Name: "RawSql", TargetMethod.ContainingType.Name: "FilterExtensions" })
                return true;
            if (operation is IArgumentOperation { Parameter.Name: "configure", Parent: IInvocationOperation group } &&
                group.TargetMethod.Name is "AndGroupIf" or "OrGroupIf" &&
                group.Arguments.Any(a => a.Parameter?.Name == "condition" && a.Value.ConstantValue is { HasValue: true, Value: false }))
                continue;
            if (operation is ILocalReferenceOperation { Type.Name: "Filter" } local &&
                (visited ??= new(SymbolEqualityComparer.Default)).Add(local.Local) &&
                Initializer(local, context) is { } initial && initial != local)
                pending.Push(initial);
            foreach (var child in operation.ChildOperations)
                pending.Push(child);
        }
        return false;
    }

    private static bool OptionalOnly(IOperation source)
    {
        while (source is IInvocationOperation call)
        {
            if (call.TargetMethod.Name == "For" && call.TargetMethod.ContainingType.Name == "Filter")
                return true;
            if (!(call.TargetMethod.Name.EndsWith("IfSpecified", StringComparison.Ordinal) ||
                call.TargetMethod.Name is "AndGroupIf" or "OrGroupIf") || Receiver(call) is not { } receiver)
                return false;
            source = receiver;
        }
        return StartsEmpty(source);
    }

    private static void Selector(OperationAnalysisContext context, IOperation value)
    {
        if (value is IConversionOperation conversion)
            value = conversion.Operand;
        if (value is not IAnonymousFunctionOperation lambda ||
            lambda.Body.Operations.FirstOrDefault() is not IReturnOperation { ReturnedValue: { } body })
            return;
        var current = body;
        while (current is IPropertyReferenceOperation or IFieldReferenceOperation)
        {
            if (current is not IMemberReferenceOperation { Instance: { } instance } ||
                current is IPropertyReferenceOperation { Property.IsIndexer: true })
                break;
            current = instance;
        }
        if (current == body || current is not IParameterReferenceOperation parameter ||
            !SymbolEqualityComparer.Default.Equals(parameter.Parameter, lambda.Symbol.Parameters[0]))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.Selector, value.Syntax.GetLocation()));
            return;
        }
        if (context.Operation is not IInvocationOperation { Syntax: InvocationExpressionSyntax syntax, SemanticModel: { } semantic } call ||
            body is not IPropertyReferenceOperation { Instance: IParameterReferenceOperation } property ||
            property.Property.GetMethod is not { } getter ||
            !context.Compilation.IsSymbolAccessibleWithin(getter, context.Compilation.Assembly) ||
            property.Property.Type is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.NotAnnotated } ||
            parameter.Type is not INamedTypeSymbol entity ||
            value.Syntax.Parent is not ArgumentSyntax argument)
            return;
        var prefix = entity.ContainingNamespace.IsGlobalNamespace ? "" : entity.ContainingNamespace.ToDisplayString() + ".";
        var fields = context.Compilation.GetTypeByMetadataName(prefix + entity.Name + "Fields");
        if (fields?.GetMembers(property.Property.Name).FirstOrDefault() is not
            IFieldSymbol { IsStatic: true, IsReadOnly: true, Type: INamedTypeSymbol { Name: "FieldRef", TypeArguments.Length: 2 } type } ||
            !SymbolEqualityComparer.Default.Equals(type.TypeArguments[0], entity) ||
            !SymbolEqualityComparer.Default.Equals(type.TypeArguments[1], property.Property.Type) ||
            !CompiledPredicateMatch.GeneratedFields(fields, entity, context.Compilation.Assembly) ||
            !UsesCompatibleMapping(call, fields))
            return;
        var field = fields.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + property.Property.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat.WithMemberOptions(SymbolDisplayMemberOptions.None));
        var replacement = syntax.ReplaceNode(argument, CompiledPredicateMatch.UseField(argument, SyntaxFactory.ParseExpression(field)));
        if (semantic.GetSpeculativeSymbolInfo(syntax.SpanStart, replacement, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol target ||
            !SymbolEqualityComparer.Default.Equals(target.ContainingType, call.TargetMethod.ContainingType) ||
            !target.Parameters.Any(p => p.Name == "field"))
            return;
        context.ReportDiagnostic(Diagnostic.Create(Rules.GeneratedField, value.Syntax.GetLocation(),
            ImmutableDictionary<string, string?>.Empty.Add("Field", field), field));
    }

    private static bool UsesCompatibleMapping(IInvocationOperation call, INamedTypeSymbol fields)
    {
        if (call.TargetMethod.Name == "Column")
            return CompiledPredicateMatch.From(call.TargetMethod.ContainingType, "EntityMapBuilder", "ZenPredicator.Sql");
        if (!CompiledPredicateMatch.From(call.TargetMethod.ContainingType, "FilterExtensions", "ZenPredicator"))
            return false;
        while (call.Parent is IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation next })
        {
            var method = next.TargetMethod;
            if (method.Name == "ToSql" && CompiledPredicateMatch.From(method.ContainingType, "SqlCompiler", "ZenPredicator.Sql"))
                return next.Arguments.Any(a => a.Parameter?.Name == "map" &&
                    a.Value is IInvocationOperation { TargetMethod.Name: "CreateMap" } factory &&
                    SymbolEqualityComparer.Default.Equals(factory.TargetMethod.ContainingType, fields));
            if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, call.TargetMethod.ContainingType))
                return false;
            if (method.Name == "ToExpression")
                return true;
            call = next;
        }
        return false;
    }

    private static bool PostgreSql(IInvocationOperation call)
    {
        for (var op = call.Parent; op != null; op = op.Parent)
        {
            if (op is IInvocationOperation { TargetMethod.Name: "ToSql" } sql)
                return sql.Arguments.Any(a => a.Value is IPropertyReferenceOperation { Property.Name: "PostgreSql" } ||
                    a.Value.Type?.Name == "PostgreSqlDialect" || a.Value is IConversionOperation { Operand.Type.Name: "PostgreSqlDialect" });
        }
        return false;
    }

    private static bool Empty(IOperation value)
    {
        while (value is IConversionOperation conversion)
            value = conversion.Operand;
        if (value is IInvocationOperation
            { TargetMethod: { Name: "Create", ContainingType: { Name: "FrozenValues", ContainingNamespace.Name: "ZenPredicator" } }, Arguments.Length: 1 } freeze)
            return Empty(freeze.Arguments[0].Value);
        return value is ICollectionExpressionOperation { Elements.Length: 0 }
            || value is IArrayCreationOperation { DimensionSizes.Length: 1 } array && array.DimensionSizes[0].ConstantValue is { HasValue: true, Value: 0 }
            || value is IInvocationOperation { TargetMethod.Name: "Empty", TargetMethod.ContainingType.SpecialType: SpecialType.System_Array }
            or IObjectCreationOperation { Type.Name: "List", Arguments.Length: 0, Initializer: null or { Initializers.Length: 0 } };
    }
}
