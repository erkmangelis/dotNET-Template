using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Acme.Notes.Analyzers;

/// <summary>EK0001: <c>DateTime.Now</c>, <c>DateTime.UtcNow</c>, <c>DateTime.Today</c>, <c>DateTimeOffset.Now</c> and <c>DateTimeOffset.UtcNow</c>.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TimeProviderAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> _clockProperties = ImmutableHashSet.Create("Now", "UtcNow", "Today");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rules.UseTimeProvider);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var dateTime = start.Compilation.GetSpecialType(SpecialType.System_DateTime);
            var dateTimeOffset = start.Compilation.GetTypeByMetadataName("System.DateTimeOffset");
            start.RegisterOperationAction(
                operation =>
                {
                    var property = ((IPropertyReferenceOperation)operation.Operation).Property;
                    if (property.IsStatic && _clockProperties.Contains(property.Name)
                        && (SymbolEqualityComparer.Default.Equals(property.ContainingType, dateTime)
                            || SymbolEqualityComparer.Default.Equals(property.ContainingType, dateTimeOffset)))
                    {
                        operation.ReportDiagnostic(Diagnostic.Create(
                            Rules.UseTimeProvider, operation.Operation.Syntax.GetLocation(), $"{property.ContainingType.Name}.{property.Name}"));
                    }
                },
                OperationKind.PropertyReference);
        });
    }
}
