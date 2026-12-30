using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Acme.Notes.Analyzers;

/// <summary>Fixes EK0003 by making the method return Task. Callers can then await it.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AsyncVoidCodeFix))]
[Shared]
public sealed class AsyncVoidCodeFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(Rules.NoAsyncVoid.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var method = root?.FindToken(context.Span.Start).Parent?.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (root is null || method is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                "Return Task",
                _ =>
                {
                    var task = SyntaxFactory.IdentifierName("Task").WithTriviaFrom(method.ReturnType);
                    return Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(method.ReturnType, task)));
                },
                equivalenceKey: nameof(AsyncVoidCodeFix)),
            context.Diagnostics);
    }
}
