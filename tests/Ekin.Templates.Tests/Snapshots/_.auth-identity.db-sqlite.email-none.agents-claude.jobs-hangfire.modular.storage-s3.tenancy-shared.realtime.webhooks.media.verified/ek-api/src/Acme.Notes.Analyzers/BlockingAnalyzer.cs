using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Acme.Notes.Analyzers;

/// <summary>EK0002: <c>task.Result</c>, <c>task.Wait()</c> and <c>task.GetAwaiter().GetResult()</c> on a Task or ValueTask.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BlockingAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rules.DoNotBlockOnTasks);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var tasks = new[]
            {
                start.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task"),
                start.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1"),
                start.Compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask"),
                start.Compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1"),
            }.OfType<INamedTypeSymbol>().ToImmutableArray();
            var awaiters = new[]
            {
                start.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.TaskAwaiter"),
                start.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.TaskAwaiter`1"),
                start.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ValueTaskAwaiter"),
                start.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ValueTaskAwaiter`1"),
            }.OfType<INamedTypeSymbol>().ToImmutableArray();

            static bool IsOneOf(ITypeSymbol type, ImmutableArray<INamedTypeSymbol> candidates) =>
                candidates.Any(candidate => SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, candidate));

            start.RegisterOperationAction(
                operation =>
                {
                    var property = ((IPropertyReferenceOperation)operation.Operation).Property;
                    if (property.Name == "Result" && IsOneOf(property.ContainingType, tasks))
                    {
                        operation.ReportDiagnostic(Diagnostic.Create(Rules.DoNotBlockOnTasks, operation.Operation.Syntax.GetLocation(), ".Result"));
                    }
                },
                OperationKind.PropertyReference);
            start.RegisterOperationAction(
                operation =>
                {
                    var method = ((IInvocationOperation)operation.Operation).TargetMethod;
                    if ((method.Name == "Wait" && IsOneOf(method.ContainingType, tasks))
                        || (method.Name == "GetResult" && IsOneOf(method.ContainingType, awaiters)))
                    {
                        operation.ReportDiagnostic(Diagnostic.Create(Rules.DoNotBlockOnTasks, operation.Operation.Syntax.GetLocation(), $".{method.Name}()"));
                    }
                },
                OperationKind.Invocation);
        });
    }
}
