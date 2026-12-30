using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace ZenPredicator;

internal static class CompiledPredicateMatch
{
    internal static Rewrite? Match(IMethodSymbol symbol, IOperation? root)
    {
        while (root is not null and not IBlockOperation)
            root = root.Parent;
        if (root is not IBlockOperation
            {
                Operations.Length: 3,
                Syntax: BlockSyntax { Statements.Count: 3, Parent: MethodDeclarationSyntax { Parent: ClassDeclarationSyntax } } body
            } block ||
            body.Statements[0] is not LocalDeclarationStatementSyntax { Declaration.Variables.Count: 1 } local ||
            local.Declaration.Variables[0] is not
            {
                Initializer.Value: InvocationExpressionSyntax
                { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToSql" } member }
            } variable ||
            body.Statements[1] is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax apply } ||
            body.Statements[2] is not ReturnStatementSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Text" } } ||
            body.DescendantTrivia().Any(t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia)))
            return null;

        if (symbol is not
            {
                IsStatic: true, IsGenericMethod: false, IsAsync: false,
                ReturnType.SpecialType: SpecialType.System_String, ContainingType:
                {
                    IsStatic: true, ContainingType: null,
                    IsGenericType: false, IsFileLocal: false
                } owner
            } ||
            owner.GetMembers(symbol.Name).Length != 1 || !owner.StaticConstructors.IsEmpty ||
            block.Operations[0] is not IVariableDeclarationGroupOperation { Declarations.Length: 1 } group ||
            group.Declarations[0].Declarators.Length != 1 ||
            group.Declarations[0].Declarators[0] is not { Initializer.Value: IInvocationOperation sql } declared ||
            sql.TargetMethod.Name != "ToSql" ||
            !From(sql.TargetMethod.ContainingType, "SqlCompiler", "ZenPredicator.Sql") ||
            sql.Arguments.Length is not (3 or 4) || !sql.Arguments[sql.Arguments.Length - 1].IsImplicit ||
            Unwrap(sql.Arguments[1].Value) is not IPropertyReferenceOperation { Property: { IsStatic: true } dialect } ||
            !From(dialect.ContainingType, "SqlDialect", "ZenPredicator.Sql") ||
            dialect.Name is not ("Sqlite" or "PostgreSql" or "SqlServer" or "MySql" or "MariaDb" or "Oracle") ||
            block.Operations[1] is not IExpressionStatementOperation statement ||
            statement.Operation is not IInvocationOperation
            {
                TargetMethod.Name: "ApplyTo",
                Instance: ILocalReferenceOperation receiver, Arguments.Length: 1
            } bind ||
            !From(bind.TargetMethod.ContainingType, "SqlPredicateResult", "ZenPredicator.Sql") ||
            Unwrap(bind.Arguments[0].Value) is not IParameterReferenceOperation { Parameter.RefKind: RefKind.None } ||
            block.Operations[2] is not IReturnOperation result ||
            result.ReturnedValue is not IPropertyReferenceOperation
            {
                Property.Name: "Text",
                Instance: ILocalReferenceOperation read
            } ||
            !Same(receiver.Local, read.Local) || !Same(receiver.Local, declared.Symbol))
            return null;

        var plan = symbol.Name + "Plan";
        bool Free(string name) => name != owner.Name && owner.GetMembers(name).IsEmpty &&
            !owner.GetMembers("Define" + name).Any(m => m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "ZenPredicator.ZenPlanAttribute"));
        if (!Free(plan) || !Free("__" + plan) || !Free(plan + "Parameters") || !Free("__" + plan + "Expressions"))
            return null;

        var op = sql.Arguments[0].Value;
        var terms = new List<(string Field, string Operation, string Type, string Value)>();
        INamedTypeSymbol? generated = null;
        while (op is IInvocationOperation call && From(call.TargetMethod.ContainingType, "FilterExtensions", "ZenPredicator"))
        {
            var operation = call.TargetMethod.Name;
            var pattern = operation is "Contains" or "StartsWith" or "EndsWith";
            if (!pattern && operation is not ("Equal" or "NotEqual") ||
                call.Arguments.Length != (pattern ? 4 : 3) || pattern && !call.Arguments[3].IsImplicit ||
                call.Arguments[1].Parameter?.Name != "field" || call.Arguments[2].Parameter?.Name != "value" ||
                Unwrap(call.Arguments[1].Value) is not IFieldReferenceOperation
                { Field: { IsStatic: true, IsReadOnly: true, Type: INamedTypeSymbol { TypeArguments.Length: 2 } type } field } ||
                !From(type, "FieldRef", "ZenPredicator.Abstractions") ||
                generated != null && !Same(generated, field.ContainingType) || !TupleName(field.Name) ||
                !HasProperty(type.TypeArguments[0] as INamedTypeSymbol, field.Name, type.TypeArguments[1]))
                return null;
            generated = field.ContainingType;
            var value = call.Arguments[2].Value;
            var expected = type.TypeArguments[1];
            if (expected is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
                value is IConversionOperation { IsImplicit: true, Conversion.IsNullable: true, OperatorMethod: null } conversion)
            {
                expected = nullable.TypeArguments[0];
                value = conversion.Operand;
            }
            if (expected is IArrayTypeSymbol || !Same(expected, value.Type) ||
                value is not (IParameterReferenceOperation { Parameter.RefKind: RefKind.None } or
                    IPropertyReferenceOperation
                {
                    Instance: IParameterReferenceOperation { Parameter.RefKind: RefKind.None },
                    Property: { IsIndexer: false, RefKind: RefKind.None }
                }))
                return null;
            var expression = value.Syntax.ToString();
            if (pattern) expression += " ?? throw new global::System.ArgumentNullException(\"value\")";
            var argumentType = value.Type!.SpecialType == SpecialType.System_String
                ? pattern || value.Type.NullableAnnotation == NullableAnnotation.None ? "string" : "string?"
                : value.Type.ToDisplayString(TypeFormat);
            terms.Add((field.Name, operation, argumentType, expression));
            op = call.Arguments[0].Value;
        }

        if (op is not IInvocationOperation { TargetMethod: { Name: "For", TypeArguments.Length: 1 } factory } ||
            !From(factory.ContainingType, "Filter", "ZenPredicator") ||
            factory.TypeArguments[0] is not INamedTypeSymbol { ContainingType: null, IsGenericType: false, IsFileLocal: false } entity ||
            !entity.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "ZenPredicator.ZenEntityAttribute") ||
            generated is null || !GeneratedFields(generated, entity, symbol.ContainingAssembly) ||
            terms.Select(t => t.Field).Distinct(StringComparer.Ordinal).Count() != terms.Count ||
            terms.Count == 1 && (!Free(plan + "Args") || terms[0].Field == plan + "Args"))
            return null;
        if (sql.Arguments.Length == 4 &&
            (sql.Arguments[2].Value is not IInvocationOperation { TargetMethod.Name: "CreateMap", Arguments.Length: 0 } map ||
                !Same(map.TargetMethod.ContainingType, generated)))
            return null;

        terms.Reverse();
        return new(member.Name.GetLocation(), owner, entity, plan, dialect.Name, variable.Identifier.Text,
            apply.ArgumentList.Arguments[0].Expression, terms);
    }

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    internal sealed class Rewrite(Location location, INamedTypeSymbol owner, INamedTypeSymbol entity, string plan,
        string dialect, string name, ExpressionSyntax command,
        List<(string Field, string Operation, string Type, string Value)> terms)
    {
        public Location Location { get; } = location;

        public (string? Arguments, string Declaration, string Body) Render()
        {
            var row = entity.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var single = terms.Count == 1;
            var fields = "(" + string.Join(", ", terms.Select(t => t.Type + " " + t.Field)) + ")";
            var arguments = single ? $"private readonly record struct {plan}Args{fields};" : null;
            var type = single ? plan + "Args" : fields;
            var values = (single ? "new" : "") + "(" + string.Join(", ", terms.Select(t => t.Value)) + ")";
            var operations = string.Concat(terms.Where(t => t.Operation != "Equal").Select(t =>
                $"[global::ZenPredicator.ZenWhere(nameof({row}.{t.Field}), global::ZenPredicator.ZenOperator.{t.Operation})]\n"));
            var declaration = $"""
                [global::ZenPredicator.ZenPredicate(typeof({row}), Dialects = global::ZenPredicator.SqlDialectFlags.{dialect})]
                {operations}private static partial global::ZenPredicator.CompiledPredicate<{row}, {type}> {plan}();
                """;
            var kind = "global::ZenPredicator.SqlDialectKind." + dialect;
            var replacement = $$"""
                {
                    var {{name}} = {{owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}.{{plan}}();
                    {{name}}.ApplyTo({{command}}, {{kind}}, {{values}});
                    return {{name}}.GetSql({{kind}});
                }
                """;
            return (arguments, declaration, replacement);
        }
    }

    private static IOperation Unwrap(IOperation value) =>
        value is IConversionOperation { IsImplicit: true, Conversion.IsReference: true } reference ? reference.Operand : value;

    internal static bool From(INamedTypeSymbol type, string name, string assembly) =>
        type.Name == name && type.ContainingAssembly?.Name == assembly &&
        type.ContainingNamespace is { Name: "ZenPredicator", ContainingNamespace.IsGlobalNamespace: true };

    private static bool Same(ISymbol? left, ISymbol? right) => SymbolEqualityComparer.Default.Equals(left, right);

    internal static ArgumentSyntax UseField(ArgumentSyntax argument, ExpressionSyntax field)
    {
        var replacement = argument.WithExpression(field.WithTriviaFrom(argument.Expression));
        return argument.NameColon is { } colon
            ? replacement.WithNameColon(colon.WithName(SyntaxFactory.IdentifierName("field")))
            : replacement;
    }

    internal static bool GeneratedFields(INamedTypeSymbol fields, INamedTypeSymbol entity, IAssemblySymbol assembly)
    {
        if (fields.ContainingType != null || fields.IsGenericType || !fields.IsStatic || fields.IsFileLocal ||
            !Same(fields.ContainingAssembly, assembly) || !Same(entity.ContainingAssembly, assembly) ||
            fields.DeclaringSyntaxReferences.Length != 1 || fields.Name != entity.Name + "Fields" ||
            !Same(fields.ContainingNamespace, entity.ContainingNamespace))
            return false;
        var name = fields.ToDisplayString();
        var path = fields.DeclaringSyntaxReferences[0].SyntaxTree.FilePath.Replace('\\', '/');
        return Same(assembly.GetTypeByMetadataName(name), fields) &&
            path.EndsWith("ZenPredicator.SourceGenerator/ZenPredicator.SourceGenerator.ZenPredicatorGenerator/" + name + ".g.cs",
                StringComparison.Ordinal);
    }

    private static bool HasProperty(INamedTypeSymbol? entity, string name, ITypeSymbol type)
    {
        for (var current = entity; current != null; current = current.BaseType)
            if (current.GetMembers(name).OfType<IPropertySymbol>().Any(p => !p.IsStatic && Same(p.Type, type)))
                return true;
        return false;
    }

    private static bool TupleName(string name) =>
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None &&
        !(name.StartsWith("Item", StringComparison.Ordinal) && name.Length > 4 && name.Substring(4).All(char.IsDigit)) &&
        name is not ("Rest" or "ToString" or "GetHashCode" or "Equals" or "CompareTo" or "Deconstruct");
}
