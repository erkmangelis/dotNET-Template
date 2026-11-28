using Microsoft.Extensions.Options;
using Wolverine;
using Wolverine.Persistence.Sagas;

namespace Acme.Notes.Api.Features.Notes;

/// <summary>
/// A long-running workflow, as a saga: when a note is created, wait; if nobody changes or deletes it
/// within <see cref="MessagingOptions.FollowUpAfterSeconds"/>, it comes due for a follow-up. Its state
/// is saved between messages, so the wait survives restarts. Each method handles one message, and the
/// saga ends when one of them calls <see cref="Saga.MarkCompleted"/>.
/// </summary>
public sealed partial class NoteFollowUp : Saga
{
    /// <summary>The note's id, which identifies the saga.</summary>
    public Guid Id { get; set; }

    public string Title { get; set; } = string.Empty;

    /// <summary>Starts the saga, and schedules the moment the follow-up comes due.</summary>
    public static (NoteFollowUp, FollowUpDue) Start(NoteCreated created, IOptions<MessagingOptions> options) =>
        (new NoteFollowUp { Id = created.NoteId, Title = created.Title },
            new FollowUpDue(created.NoteId, TimeSpan.FromSeconds(options.Value.FollowUpAfterSeconds)));

    /// <summary>Someone came back to the note, so it needs no follow-up.</summary>
    public void Handle([SagaIdentityFrom(nameof(NoteUpdated.NoteId))] NoteUpdated _) => MarkCompleted();

    public void Handle([SagaIdentityFrom(nameof(NoteDeleted.NoteId))] NoteDeleted _) => MarkCompleted();

    /// <summary>The wait is over. Ends the saga and hands the follow-up on as a message of its own.</summary>
    public NoteFollowUpDue Handle(FollowUpDue _)
    {
        MarkCompleted();
        return new NoteFollowUpDue(Id, Title);
    }

    // Changes to a note whose follow-up already ended, or started before this saga existed: nothing to do.
    public static void NotFound(NoteUpdated _)
    {
    }

    public static void NotFound(NoteDeleted _)
    {
    }

    /// <summary>The saga's own timer. A <see cref="TimeoutMessage"/> is dropped when its saga has already ended.</summary>
    public sealed record FollowUpDue(Guid Id, TimeSpan After) : TimeoutMessage(After);
}

/// <summary>A note nobody came back to. Reacting to it here keeps the saga small: send a reminder, for example.</summary>
public sealed record NoteFollowUpDue(Guid NoteId, string Title);

public static partial class NoteFollowUpDueHandler
{
    public static void Handle(NoteFollowUpDue due, ILogger<NoteFollowUpDue> logger) => LogDue(logger, due.NoteId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Note {NoteId} is due a follow-up")]
    private static partial void LogDue(ILogger logger, Guid noteId);
}
