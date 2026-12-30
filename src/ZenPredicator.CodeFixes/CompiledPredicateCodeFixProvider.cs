using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace ZenPredicator.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CompiledPredicateCodeFixProvider)), Shared]
public sealed class CompiledPredicateCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["ZPRD0012"];
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var root = await document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root?.FindNode(context.Span).FirstAncestorOrSelf<MethodDeclarationSyntax>() is not
            { Parent: ClassDeclarationSyntax owner, Body: { } body } method ||
            await document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false) is not { } semantic ||
            semantic.GetDeclaredSymbol(method, context.CancellationToken) is not { } symbol ||
            CompiledPredicateMatch.Match(symbol, semantic.GetOperation(body, context.CancellationToken)) is not { } match ||
            match.Location.SourceSpan != context.Span)
            return;
        var plan = match.Render();
        if (ParseMemberDeclaration(plan.Declaration) is not { } declaration)
            return;
        var replacement = owner.ReplaceNode(body, ParseStatement(plan.Body).WithTriviaFrom(body).WithAdditionalAnnotations(Formatter.Annotation));
        if (plan.Arguments != null && ParseMemberDeclaration(plan.Arguments) is { } arguments)
            replacement = replacement.AddMembers(arguments.WithAdditionalAnnotations(Formatter.Annotation));
        replacement = replacement.AddMembers(declaration.WithAdditionalAnnotations(Formatter.Annotation));
        if (!owner.Modifiers.Any(SyntaxKind.PartialKeyword))
            replacement = replacement.AddModifiers(Token(SyntaxKind.PartialKeyword).WithTrailingTrivia(Space));
        var edited = root.ReplaceNode(owner, replacement);
        context.RegisterCodeFix(CodeAction.Create("Extract compiled predicate",
            _ => Task.FromResult(document.WithSyntaxRoot(edited)), "ZPRD0012"), context.Diagnostics);
    }
}
