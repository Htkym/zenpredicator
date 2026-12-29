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
        bool Free(string name) => name != owner.Name && owner.GetMembers(name).IsEmpty;
        if (!Free(plan) || !Free("__" + plan) || !Free(plan + "Parameters") || !Free("__" + plan + "Expressions"))
            return null;

        var op = sql.Arguments[0].Value;
        var fields = new string[3];
        var values = new SyntaxNode[3];
        INamedTypeSymbol? generated = null;
        for (int i = 2; i >= 0; i--)
        {
            var operation = i == 0 ? "Equal" : i == 1 ? "NotEqual" : "Contains";
            if (op is not IInvocationOperation call || call.TargetMethod.Name != operation ||
                !From(call.TargetMethod.ContainingType, "FilterExtensions", "ZenPredicator") ||
                call.Arguments.Length != (i == 2 ? 4 : 3) || i == 2 && !call.Arguments[3].IsImplicit ||
                call.Arguments[1].Parameter?.Name != "field" || call.Arguments[2].Parameter?.Name != "value" ||
                Unwrap(call.Arguments[1].Value) is not IFieldReferenceOperation
                { Field: { IsStatic: true, IsReadOnly: true, Type: INamedTypeSymbol { TypeArguments.Length: 2 } type } field } ||
                !From(type, "FieldRef", "ZenPredicator.Abstractions") ||
                generated != null && !Same(generated, field.ContainingType) || !TupleName(field.Name) ||
                !HasProperty(type.TypeArguments[0] as INamedTypeSymbol, field.Name, type.TypeArguments[1]))
                return null;
            generated = field.ContainingType;
            fields[i] = field.Name;
            var value = call.Arguments[2].Value;
            if (i == 1 && dialect.Name is "Sqlite" or "PostgreSql" &&
                type.TypeArguments[1] is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
                nullable.TypeArguments[0].SpecialType == SpecialType.System_Int32 &&
                value is IConversionOperation { Conversion.IsNullable: true, OperatorMethod: null } conversion)
                value = conversion.Operand;
            else if (type.TypeArguments[1].SpecialType != (i == 2 ? SpecialType.System_String : SpecialType.System_Int32))
                return null;
            if (value.Type?.SpecialType != (i == 2 ? SpecialType.System_String : SpecialType.System_Int32) ||
                value is not (IParameterReferenceOperation { Parameter.RefKind: RefKind.None } or
                    IPropertyReferenceOperation
                {
                    Instance: IParameterReferenceOperation { Parameter.RefKind: RefKind.None },
                    Property: { IsIndexer: false, RefKind: RefKind.None }
                }))
                return null;
            values[i] = value.Syntax;
            op = call.Arguments[0].Value;
        }

        if (op is not IInvocationOperation { TargetMethod: { Name: "For", TypeArguments.Length: 1 } factory } ||
            !From(factory.ContainingType, "Filter", "ZenPredicator") ||
            factory.TypeArguments[0] is not INamedTypeSymbol { ContainingType: null, IsGenericType: false, IsFileLocal: false } entity ||
            !entity.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "ZenPredicator.ZenEntityAttribute") ||
            !GeneratedFields(generated!, entity, symbol.ContainingAssembly) ||
            fields.Distinct(StringComparer.Ordinal).Count() != 3)
            return null;
        if (sql.Arguments.Length == 4 &&
            (sql.Arguments[2].Value is not IInvocationOperation { TargetMethod.Name: "CreateMap", Arguments.Length: 0 } map ||
                !Same(map.TargetMethod.ContainingType, generated)))
            return null;

        return new(member.Name.GetLocation(), owner, entity, plan, dialect.Name, variable.Identifier.Text,
            apply.ArgumentList.Arguments[0].Expression, fields, values);
    }

    internal sealed class Rewrite(Location location, INamedTypeSymbol owner, INamedTypeSymbol entity, string plan,
        string dialect, string name, ExpressionSyntax command, string[] fields, SyntaxNode[] values)
    {
        public Location Location { get; } = location;

        public (string Declaration, string Body) Render()
        {
            var row = entity.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var declaration = $"""
                [global::ZenPredicator.ZenPredicate(typeof({row}), Dialects = global::ZenPredicator.SqlDialectFlags.{dialect})]
                [global::ZenPredicator.ZenWhere(nameof({row}.{fields[1]}), global::ZenPredicator.ZenOperator.NotEqual)]
                [global::ZenPredicator.ZenWhere(nameof({row}.{fields[2]}), global::ZenPredicator.ZenOperator.Contains)]
                private static partial global::ZenPredicator.CompiledPredicate<{row}, (int {fields[0]}, int {fields[1]}, string {fields[2]})> {plan}();
                """;
            var kind = "global::ZenPredicator.SqlDialectKind." + dialect;
            var replacement = $$"""
                {
                    var {{name}} = {{owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}}.{{plan}}();
                    {{name}}.ApplyTo({{command}}, {{kind}}, ({{values[0]}}, {{values[1]}}, {{values[2]}} ?? throw new global::System.ArgumentNullException("value")));
                    return {{name}}.GetSql({{kind}});
                }
                """;
            return (declaration, replacement);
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
