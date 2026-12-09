using System.ComponentModel.DataAnnotations;

namespace Acme.Notes.Api.Features.Ai;

/// <summary>AI settings, bound from the <c>Ai</c> section. See docs/ai.md.</summary>
internal sealed class AiOptions
{
    public const string SectionName = "Ai";

    /// <summary>
    /// The OpenAI-compatible address: <c>https://api.openai.com/v1</c>, an Azure OpenAI resource's
    /// <c>https://&lt;name&gt;.openai.azure.com/openai/v1</c>, or any server that speaks the same protocol.
    /// Calls go through the outbound client <c>OutboundHttp:Ai</c> (timeouts, retries, and this host as
    /// the only one allowed).
    /// </summary>
    [Required]
    public Uri? Endpoint { get; set; }

    /// <summary>The provider's key. Keep it in user secrets or an environment variable, never in appsettings.json.</summary>
    [Required]
    public string? Key { get; set; }

    /// <summary>The model that answers chat, summaries and questions.</summary>
    [Required]
    public string ChatModel { get; set; } = "";

    /// <summary>
    /// The instructions every chat starts with. Callers send only user and assistant turns, so they
    /// cannot replace them.
    /// </summary>
    [Required]
    public string SystemPrompt { get; set; } = "You are a helpful assistant inside a notes app. Answer briefly and plainly.";

    /// <summary>The longest answer a call may produce, in tokens: the cap on what one call can cost.</summary>
    [Range(16, 32_000)]
    public int MaxOutputTokens { get; set; } = 2048;

    /// <summary>
    /// Prices by model id, per million tokens, in one currency of your choice. A model without a price
    /// is recorded at no cost, and the logs say so.
    /// </summary>
    public Dictionary<string, AiModelPrice> Prices { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public AiLimits Limits { get; set; } = new();

    public static bool AreValid(AiOptions options) =>
        options.Prices.Values.All(price => price.InputPerMillion >= 0 && price.OutputPerMillion >= 0);
}

/// <summary>What a model costs per million tokens, in the currency of <see cref="AiLimits.MonthlyBudget"/>.</summary>
internal sealed class AiModelPrice
{
    public decimal InputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }
}

/// <summary>
/// What AI may use. Each call is checked before it is made and counted after, from the usage the
/// provider reports. 0 turns a limit off.
/// </summary>
internal sealed class AiLimits
{
    /// <summary>Tokens (prompt and answer) one user may use per UTC day.</summary>
    [Range(0, long.MaxValue)]
    public long TokensPerUserPerDay { get; set; } = 200_000;

    /// <summary>
    /// What the whole app may spend per calendar month (UTC), in the currency of <see cref="AiOptions.Prices"/>.
    /// The last line of defence against a bug or an abuser running up the bill.
    /// </summary>
    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal MonthlyBudget { get; set; } = 100;
}
