using System.ComponentModel.DataAnnotations;

namespace MyProject.Api.Features.Ai;

/// <summary>A conversation so far. The app adds its own instructions first (<c>Ai:SystemPrompt</c>).</summary>
public sealed record AiChatRequest : IValidatableObject
{
    /// <summary>The longest conversation, in characters over every message.</summary>
    public const int MaxCharacters = 32_000;

    /// <summary>The turns, oldest first. The last is the user's new message.</summary>
    [Required]
    [MinLength(1)]
    [MaxLength(50)]
    public IReadOnlyList<AiChatTurn>? Messages { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Messages?.Sum(message => message.Content?.Length ?? 0) > MaxCharacters)
        {
            yield return new ValidationResult($"The messages are longer than {MaxCharacters} characters in all.", [nameof(Messages)]);
        }
    }
}

/// <summary>One turn. Only "user" and "assistant": callers never send the app's instructions.</summary>
public sealed record AiChatTurn
{
    [Required]
    [AllowedValues("user", "assistant")]
    public string? Role { get; init; }

    [Required]
    [StringLength(AiChatRequest.MaxCharacters, MinimumLength = 1)]
    public string? Content { get; init; }
}

/// <summary>The model's answer and what it used.</summary>
public sealed record AiChatResponse(string Reply, AiUsageSummary Usage);

/// <summary>What one call used.</summary>
/// <param name="Model">The model that answered.</param>
/// <param name="InputTokens">Tokens of the prompt, the app's instructions included.</param>
/// <param name="OutputTokens">Tokens of the answer.</param>
/// <param name="Cost">In the currency of <c>Ai:Prices</c>; 0 for a model without a price.</param>
/// <param name="Estimated">True when the provider reported no usage and the tokens are estimated from the text.</param>
public sealed record AiUsageSummary(string Model, long InputTokens, long OutputTokens, decimal Cost, bool Estimated);

/// <summary>One event of a streamed answer: text as it arrives, then the usage, or an error.</summary>
/// <param name="Text">The next part of the answer (event "delta").</param>
/// <param name="Usage">What the call used (event "usage", the last one).</param>
/// <param name="Error">Why the answer stopped early (event "error", the last one).</param>
public sealed record AiStreamEvent(string? Text = null, AiUsageSummary? Usage = null, string? Error = null);

/// <summary>A note's summary.</summary>
public sealed record NoteSummaryResponse(Guid NoteId, string Summary, AiUsageSummary Usage);

/// <summary>Use against the limits. A null limit is off.</summary>
/// <param name="TokensToday">The caller's tokens today (UTC); null for an anonymous caller.</param>
/// <param name="DailyTokenLimit">Tokens one user may use per day.</param>
#if (UseTenancy)
/// <param name="OrganizationTokensThisMonth">The organization's tokens this month (UTC).</param>
/// <param name="OrganizationMonthlyTokenLimit">Tokens one organization may use per month.</param>
#endif
/// <param name="SpentThisMonth">What the whole app spent this month.</param>
/// <param name="MonthlyBudget">What the whole app may spend per month.</param>
public sealed record AiUsageReport(
    long? TokensToday,
    long? DailyTokenLimit,
#if (UseTenancy)
    long? OrganizationTokensThisMonth,
    long? OrganizationMonthlyTokenLimit,
#endif
    decimal SpentThisMonth,
    decimal? MonthlyBudget);
#if (UseAuth)

/// <summary>A period of usage for the admin report. Both ends are optional: this month so far by default.</summary>
public sealed record AiUsageTotalsQuery
{
    /// <summary>The first moment counted.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>The moment after the last one counted.</summary>
    public DateTimeOffset? To { get; init; }
}

/// <summary>What one model used for one operation over the period.</summary>
public sealed record AiUsageTotal(string Model, string Operation, long Calls, long InputTokens, long OutputTokens, decimal Cost);

/// <summary>The admin report: the period and its totals, most expensive first.</summary>
public sealed record AiUsageTotals(DateTimeOffset From, DateTimeOffset To, IReadOnlyList<AiUsageTotal> Totals);
#endif
#if (UseRag)

/// <summary>A question to answer from the caller's own notes.</summary>
public sealed record AiAskRequest
{
    [Required]
    [StringLength(2000, MinimumLength = 1)]
    public string? Question { get; init; }
}

/// <summary>The answer, and the notes it was grounded in. The answer cites them as [1], [2], ...</summary>
public sealed record AiAskResponse(string Answer, IReadOnlyList<AiSource> Sources, AiUsageSummary Usage);

/// <summary>A part of a note an answer was given from.</summary>
/// <param name="Number">The number the answer cites it by.</param>
/// <param name="NoteId">The note.</param>
/// <param name="Title">The note's title.</param>
/// <param name="Text">The part of the note.</param>
public sealed record AiSource(int Number, Guid NoteId, string Title, string Text);

/// <summary>Notes like a text, by what they mean rather than their words.</summary>
public sealed record SimilarNotesQuery
{
    [Required]
    [StringLength(2000, MinimumLength = 1)]
    public string? Q { get; init; }

    [Range(1, 50)]
    public int? Limit { get; init; }

    internal int Count => Limit ?? 10;
}

/// <summary>A note like the text, closest first.</summary>
/// <param name="NoteId">The note.</param>
/// <param name="Title">The note's title.</param>
/// <param name="Text">Its part closest to the text.</param>
/// <param name="Similarity">Cosine similarity, from -1 to 1; higher is closer. Only comparable within one query.</param>
public sealed record SimilarNote(Guid NoteId, string Title, string Text, double Similarity);
#if (UseAuth)

/// <summary>The retrieval index: notes it holds, how many wait to be embedded, and how many failed.</summary>
public sealed record RetrievalStatus(int Notes, int Pending, int Failed, int Chunks);
#endif
#endif
