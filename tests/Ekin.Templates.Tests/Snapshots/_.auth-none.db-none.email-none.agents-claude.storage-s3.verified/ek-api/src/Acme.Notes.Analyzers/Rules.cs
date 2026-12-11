using Microsoft.CodeAnalysis;

namespace Acme.Notes.Analyzers;

/// <summary>The rules, in one place. Change a rule's severity per folder in .editorconfig.</summary>
internal static class Rules
{
    private const string Category = "Design";

    public static readonly DiagnosticDescriptor UseTimeProvider = new(
        "EK0001",
        "Read the time from TimeProvider",
        "'{0}' reads the clock directly; take a TimeProvider and call GetUtcNow(), so tests can set the time",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Code that reads the system clock cannot be tested at a chosen time. Inject TimeProvider (TimeProvider.System in production, FakeTimeProvider in tests).");

    public static readonly DiagnosticDescriptor DoNotBlockOnTasks = new(
        "EK0002",
        "Do not block on asynchronous work",
        "'{0}' blocks a thread until the task finishes; await it instead",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Blocking on a task holds a thread-pool thread for the whole wait, which starves the server under load and can deadlock.");

    public static readonly DiagnosticDescriptor NoAsyncVoid = new(
        "EK0003",
        "Do not write async void methods",
        "'{0}' is async void: nothing can await it, and an exception it throws stops the process; return Task",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "An exception in an async void method is rethrown on the thread pool, where nothing can catch it. Only event handlers need async void.");
}
