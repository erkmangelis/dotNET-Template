namespace Acme.Notes.Api.Infrastructure.Messaging;

/// <summary>
/// Runs a message handler's work in a dependency-injection scope of its own. Wolverine compiles the
/// code that calls a handler into an assembly of its own, which sees only public types, and it
/// refuses a handler that asks for <see cref="IServiceProvider"/>. This app's services are internal,
/// so a public handler takes the public <see cref="IServiceScopeFactory"/> and resolves them here:
/// <code>
/// public sealed class NoteEventsHandler
/// {
///     public Task Handle(NoteCreated message, IServiceScopeFactory scopes, CancellationToken cancellationToken) =>
///         MessageScope.RunAsync(scopes, services => services.GetRequiredService&lt;NoteIndexer&gt;().AddAsync(message.Id, cancellationToken));
/// }
/// </code>
/// See docs/messaging.md.
/// </summary>
public static class MessageScope
{
    public static async Task RunAsync(IServiceScopeFactory scopes, Func<IServiceProvider, Task> work)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(work);
        await using var scope = scopes.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }
}
