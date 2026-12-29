using System.Collections.Immutable;
using System.Composition;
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
    public override ImmutableArray<string> FixableDiagnosticIds => ["ZPRD0005", "ZPRD0010"];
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
            if (diagnostic.Id == "ZPRD0010" && diagnostic.Properties.TryGetValue("Field", out var field) && field != null &&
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
}
