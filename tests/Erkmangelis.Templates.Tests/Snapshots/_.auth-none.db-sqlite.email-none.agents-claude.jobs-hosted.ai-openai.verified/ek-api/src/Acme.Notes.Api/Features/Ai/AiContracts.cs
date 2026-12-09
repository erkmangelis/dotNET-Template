using System.ComponentModel.DataAnnotations;

namespace Acme.Notes.Api.Features.Ai;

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
/// <param name="SpentThisMonth">What the whole app spent this month.</param>
/// <param name="MonthlyBudget">What the whole app may spend per month.</param>
public sealed record AiUsageReport(
    long? TokensToday,
    long? DailyTokenLimit,
    decimal SpentThisMonth,
    decimal? MonthlyBudget);
