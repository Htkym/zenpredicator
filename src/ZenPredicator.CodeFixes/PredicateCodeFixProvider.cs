using System.Collections.Immutable;
using System.Composition;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace ZenPredicator.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PredicateCodeFixProvider)), Shared]
public sealed class PredicateCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["ZPRD0003", "ZPRD0005", "ZPRD0010"];
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var root = await document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root == null)
            return;
        var node = root.FindNode(context.Span, getInnermostNodeForTie: true);
        foreach (var diagnostic in context.Diagnostics)
        {
            if (diagnostic.Id == "ZPRD0003" && node is InterpolatedStringExpressionSyntax sql &&
                sql.Parent is ArgumentSyntax { NameColon: null, Parent: ArgumentListSyntax { Arguments.Count: 1 } list })
            {
                var semantic = await document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
                if (semantic != null && Parameterize(sql, semantic, context.CancellationToken) is { } arguments)
                    Register("Bind SQL parameters", diagnostic, list, list.WithArguments(arguments));
            }
            else if (diagnostic.Id == "ZPRD0010" && diagnostic.Properties.TryGetValue("Field", out var field) && field != null &&
                node.FirstAncestorOrSelf<ArgumentSyntax>() is { } argument)
            {
                var expression = ParseExpression(field).WithAdditionalAnnotations(Simplifier.Annotation);
                Register("Use generated field", diagnostic, argument, CompiledPredicateMatch.UseField(argument, expression));
            }
            else if (diagnostic.Id == "ZPRD0005" && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is
            { Expression: MemberAccessExpressionSyntax access } call)
            {
                var semantic = await document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
                if (semantic?.GetTypeInfo(access.Expression, context.CancellationToken).Type is not INamedTypeSymbol { Name: "Filter", TypeArguments.Length: 1 } receiver)
                    continue;
                var method = access.Name.Identifier.ValueText;
                var or = method.StartsWith("Or", StringComparison.Ordinal);
                var group = or ? "OrGroup" : "AndGroup";
                var replacement = call.WithExpression(access.WithName(IdentifierName(group)));
                if (method is not ("And" or "Or"))
                {
                    var empty = ParseExpression(receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".Empty")
                        .WithAdditionalAnnotations(Simplifier.Annotation);
                    var inner = access.Name.WithIdentifier(Identifier(or ? method.Substring(2) : method));
                    var clause = call.WithExpression(access.WithExpression(empty).WithName(inner)).WithoutTrivia();
                    replacement = replacement.WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(clause))));
                }
                else if (replacement.ArgumentList.Arguments.FirstOrDefault() is { NameColon: { } colon } argumentToGroup)
                {
                    replacement = replacement.ReplaceNode(argumentToGroup, argumentToGroup.WithNameColon(colon.WithName(IdentifierName("group"))));
                }
                Register("Group condition with " + group, diagnostic, call, replacement);
            }
        }

        void Register(string title, Diagnostic diagnostic, SyntaxNode original, SyntaxNode replacement)
        {
            var edited = replacement.WithTriviaFrom(original).WithAdditionalAnnotations(Formatter.Annotation);
            context.RegisterCodeFix(CodeAction.Create(title,
                _ => Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(original, edited))), diagnostic.Id), diagnostic);
        }
    }

    private static SeparatedSyntaxList<ArgumentSyntax>? Parameterize(InterpolatedStringExpressionSyntax sql,
        SemanticModel semantic, CancellationToken token)
    {
        var template = new StringBuilder();
        var values = new List<ArgumentSyntax>();
        foreach (var part in sql.Contents)
        {
            if (part is InterpolatedStringTextSyntax text)
            {
                var literal = text.TextToken.ValueText;
                if (literal.IndexOfAny(['{', '}', '\'', '"', '#', '$', '[', ']', '`']) >= 0 || literal.Contains("--") || literal.Contains("/*") ||
                    values.Count > 0 && literal.Length > 0 && !char.IsWhiteSpace(literal[0]) && literal[0] != ')')
                    return null;
                template.Append(literal);
                continue;
            }
            if (part is not InterpolationSyntax { AlignmentClause: null, FormatClause: null } hole ||
                semantic.GetTypeInfo(hole.Expression, token).Type is not { IsRefLikeType: false } type ||
                type.TypeKind is TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Array)
                return null;
            var end = template.Length - 1;
            while (end >= 0 && char.IsWhiteSpace(template[end])) end--;
            if (end < 0 || template[end] is not ('=' or '<' or '>'))
                return null;
            template.Append('{').Append(values.Count).Append('}');
            values.Add(Argument(hole.Expression));
        }
        if (values.Count == 0) return null;
        values.Insert(0, Argument(LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(template.ToString()))));
        return SeparatedList(values);
    }
}
