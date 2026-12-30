using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Acme.Notes.Analyzers;

/// <summary>EK0003: async void methods and local functions, other than event handlers.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AsyncVoidAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rules.NoAsyncVoid);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var eventArgs = start.Compilation.GetTypeByMetadataName("System.EventArgs");
            start.RegisterSymbolAction(
                symbol =>
                {
                    var method = (IMethodSymbol)symbol.Symbol;
                    if (method.IsAsync && method.ReturnsVoid && !IsEventHandler(method, eventArgs))
                    {
                        symbol.ReportDiagnostic(Diagnostic.Create(Rules.NoAsyncVoid, method.Locations[0], method.Name));
                    }
                },
                SymbolKind.Method);
        });
    }

    /// <summary>(object sender, SomethingEventArgs e): the one shape that has to be async void.</summary>
    private static bool IsEventHandler(IMethodSymbol method, INamedTypeSymbol? eventArgs) =>
        eventArgs is not null
        && method.Parameters.Length == 2
        && method.Parameters[0].Type.SpecialType == SpecialType.System_Object
        && InheritsFrom(method.Parameters[1].Type, eventArgs);

    private static bool InheritsFrom(ITypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }
}
