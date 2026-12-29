using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace ZenPredicator.SourceGenerator;

internal static partial class ModelReader
{
    public static Input Definition(GeneratorAttributeSyntaxContext context, CancellationToken token)
    {
        var method = (IMethodSymbol)context.TargetSymbol;
        var owner = method.ContainingType;
        var declaration = (MethodDeclarationSyntax)context.TargetNode;
        var location = declaration.Identifier.GetLocation();
        var compilation = context.SemanticModel.Compilation;
        if (!owner.IsStatic || owner.IsGenericType || owner.ContainingType != null || owner.IsFileLocal ||
            declaration.Parent is not ClassDeclarationSyntax parent || !parent.Modifiers.Any(SyntaxKind.PartialKeyword) ||
            !method.IsStatic || method.IsGenericMethod || !method.ReturnsVoid || method.IsAsync ||
            !method.Name.StartsWith("Define", StringComparison.Ordinal) ||
            method.Parameters.Length != 1 || method.Parameters[0].Type is not INamedTypeSymbol { TypeArguments.Length: 2 } plan ||
            plan.TypeArguments[0] is not INamedTypeSymbol entity || plan.TypeArguments[1] is not INamedTypeSymbol args ||
            !SymbolEqualityComparer.Default.Equals(plan.OriginalDefinition, compilation.GetTypeByMetadataName("ZenPredicator.IQueryPlan`2")) ||
            !Accessible(entity, compilation))
            return Invalid("use static void DefineName(IQueryPlan<TEntity, TArgs> plan) in a top-level static partial class", location);

        if (entity.NullableAnnotation == NullableAnnotation.Annotated || args.NullableAnnotation == NullableAnnotation.Annotated)
            return Invalid("use non-nullable entity and argument types for the plan", location);

        var name = method.Name.Substring("Define".Length);
        if (!SyntaxFacts.IsValidIdentifier(name) || name == owner.Name || !owner.GetMembers(name).IsEmpty ||
            owner.GetMembers(method.Name).Length > 1)
            return Invalid("choose an available plan name after Define", location);
        var attributes = method.GetAttributes();
        if (attributes.Any(a => Is(a, "ZenWhere") || Is(a, "ZenOrderBy") || Is(a, "ZenQuery") || Is(a, "ZenPredicate")))
            return Invalid("specify all plan conditions in the definition body", location);
        var dialects = Dialects(context.Attributes[0]);
        if (dialects is <= 0 or > 63)
            return Invalid("select at least one supported dialect", location);
        var expression = declaration.ExpressionBody?.Expression ??
            (declaration.Body is { Statements.Count: 1 } body && body.Statements[0] is ExpressionStatementSyntax statement
                ? statement.Expression : null);
        var operation = expression is null ? null : context.SemanticModel.GetOperation(expression, token);
        var clauses = new List<(IPropertySymbol Field, IPropertySymbol Argument, string Operation)>();
        while (operation is IInvocationOperation call)
        {
            token.ThrowIfCancellationRequested();
            var op = call.TargetMethod;
            if (!SymbolEqualityComparer.Default.Equals(op.ContainingType, plan) ||
                op.Name is not ("Equal" or "NotEqual" or "Contains" or "EqualIfSpecified" or "NotEqualIfSpecified" or "ContainsIfSpecified") ||
                call.Arguments.Length != 2 || call.Arguments[0].Parameter?.Ordinal != 0 ||
                SelectorProperty(call.Arguments[0]) is not { } column || SelectorProperty(call.Arguments[1]) is not { } read ||
                clauses.Any(c => c.Field.Name == column.Name || c.Argument.Name == read.Name))
                return Invalid("select distinct properties directly from each lambda parameter", call.Syntax.GetLocation());
            clauses.Add((column, read, op.Name));
            operation = call.Instance;
        }

        if (clauses.Count == 0 || operation is not IParameterReferenceOperation root ||
            !SymbolEqualityComparer.Default.Equals(root.Parameter, method.Parameters[0]))
            return Invalid("use a single chain on the plan parameter or use Filter.For for dynamic conditions", location);

        var slots = ImmutableArray.CreateBuilder<ConditionModel>();
        var inherited = ImmutableArray.CreateBuilder<(string, string)>();
        clauses.Reverse();
        foreach (var (field, argument, op) in clauses)
        {
            var model = Property(field);
            if (!ValidIdentifier(model.Column, dialects))
                return new(Error: Issue.At(8, model.Column, SourceLocation(field, location)));
            var type = Underlying(field.Type);
            var optional = op.EndsWith("IfSpecified", StringComparison.Ordinal);
            if (!Scalar(type) || type is IArrayTypeSymbol ||
                !SymbolEqualityComparer.Default.Equals(type, Underlying(argument.Type)) ||
                !optional && !model.Nullable && Nullable(argument.Type) && argument.Type.IsValueType ||
                optional && argument.Type.IsValueType && !Nullable(argument.Type))
                return Invalid($"use matching scalar types for '{field.Name}' and '{argument.Name}'", location);
            if (!SymbolEqualityComparer.Default.Equals(argument.ContainingType, args))
                inherited.Add((argument.Name, argument.ContainingType.ToDisplayString(TypeFormat)));
            var kind = optional ? op.Substring(0, op.Length - "IfSpecified".Length) : op;
            slots.Add(new(model, argument.Type.ToDisplayString(TypeFormat), kind, Nullable(argument.Type), Storage(type), slots.Count)
            { Argument = argument.Name, Optional = optional });
        }

        if (slots.Any(s => s.Optional))
        {
            if (!Available(owner, name + "Predicate"))
                return Invalid("choose an available optional predicate name after Define", location);
            if (slots.All(s => s.Optional) || entity.ContainingType is not null ||
                !SymbolEqualityComparer.Default.Equals(entity.ContainingAssembly, compilation.Assembly) ||
                !entity.GetAttributes().Any(a => Is(a, "ZenEntity")) ||
                slots.Any(s => s.Field.Name == "CreateMap" || s.Field.Name == entity.Name + "Fields"))
                return Invalid("use a local top-level ZenEntity, a mandatory condition, and generated fields for optional plans", location);
            if (attributes.Any(a => Is(a, "ZenNpgsqlBinding")))
                return Invalid("use ZenNpgsqlBinding only for fixed plans", location);
        }
        else if (!HelpersAvailable(owner, name, query: false))
            return Invalid("choose an available plan name after Define", location);

        var dapper = compilation.GetTypeByMetadataName("Dapper.SqlMapper+IDynamicParameters") != null;
        var integer = slots.All(s => s.Type == "int" && s.Operation is "Equal" or "NotEqual");
        return new(Predicate: new PredicateModel(entity.ToDisplayString(TypeFormat), Namespace(owner), owner.Name,
            SyntaxFacts.GetText(method.DeclaredAccessibility), name, args.ToDisplayString(TypeFormat),
            new(slots.ToImmutable()), dialects, dapper, null,
            NpgsqlBinding(attributes, dialects, integer, compilation), clauses.Any(c => CanRunUserCode(c.Argument)),
            false, new(inherited.ToImmutable()))
        { Definition = true });
    }

    private static IPropertySymbol? SelectorProperty(IArgumentOperation argument)
    {
        if (argument.Value is not IDelegateCreationOperation
            { Target: IAnonymousFunctionOperation { Symbol.Parameters.Length: 1, Body.Operations.Length: 1 } lambda } ||
            lambda.Body.Operations[0] is not IReturnOperation { ReturnedValue: { } value })
            return null;

        if (value is IConversionOperation { IsImplicit: true, Conversion.IsNullable: true } lift)
            value = lift.Operand;
        return value is IPropertyReferenceOperation
        {
            Instance: IParameterReferenceOperation receiver,
            Property: { RefKind: RefKind.None, IsIndexer: false } property
        } && SymbolEqualityComparer.Default.Equals(receiver.Parameter, lambda.Symbol.Parameters[0])
            ? property : null;
    }
}
