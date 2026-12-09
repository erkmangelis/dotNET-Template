using System.ComponentModel.DataAnnotations;

namespace MyProject.Api.Features.Ai;

/// <summary>AI settings, bound from the <c>Ai</c> section. See docs/ai.md.</summary>
internal sealed class AiOptions
{
    public const string SectionName = "Ai";

    /// <summary>
#if (UseOllama)
    /// The model server's OpenAI-compatible address. Ollama serves it at <c>http://localhost:11434/v1</c>;
    /// any other OpenAI-compatible server works the same way. Calls go through the outbound client
    /// <c>OutboundHttp:Ai</c> (timeouts, retries, and this host as the only one allowed).
#else
    /// The OpenAI-compatible address: <c>https://api.openai.com/v1</c>, an Azure OpenAI resource's
    /// <c>https://&lt;name&gt;.openai.azure.com/openai/v1</c>, or any server that speaks the same protocol.
    /// Calls go through the outbound client <c>OutboundHttp:Ai</c> (timeouts, retries, and this host as
    /// the only one allowed).
#endif
    /// </summary>
    [Required]
    public Uri? Endpoint { get; set; }
#if (UseOpenAi)

    /// <summary>The provider's key. Keep it in user secrets or an environment variable, never in appsettings.json.</summary>
    [Required]
    public string? Key { get; set; }
#else

    /// <summary>A key, for a server that asks for one. Ollama does not.</summary>
    public string? Key { get; set; }
#endif

    /// <summary>The model that answers chat, summaries and questions.</summary>
    [Required]
    public string ChatModel { get; set; } = "";
#if (UseRag)

    /// <summary>
    /// The model that turns text into vectors. Its vectors must have <see cref="RetrievalDbContext.Dimensions"/>
    /// numbers: changing to a model with another size needs a migration and a reindex.
    /// </summary>
    [Required]
    public string EmbeddingModel { get; set; } = "";
#endif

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
#if (UseRag)

    public RetrievalOptions Retrieval { get; set; } = new();
#endif

#if (UseRag)
    public static bool AreValid(AiOptions options) =>
        options.Prices.Values.All(price => price.InputPerMillion >= 0 && price.OutputPerMillion >= 0)
        && options.Retrieval.RetryDelaysSeconds.All(delay => delay >= 0);
#else
    public static bool AreValid(AiOptions options) =>
        options.Prices.Values.All(price => price.InputPerMillion >= 0 && price.OutputPerMillion >= 0);
#endif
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
#if (UseTenancy)

    /// <summary>Tokens one organization may use per calendar month (UTC).</summary>
    [Range(0, long.MaxValue)]
    public long TokensPerOrganizationPerMonth { get; set; } = 5_000_000;
#endif

    /// <summary>
    /// What the whole app may spend per calendar month (UTC), in the currency of <see cref="AiOptions.Prices"/>.
    /// The last line of defence against a bug or an abuser running up the bill.
    /// </summary>
    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal MonthlyBudget { get; set; } = 100;
}
#if (UseRag)

/// <summary>Retrieval settings, the <c>Ai:Retrieval</c> section.</summary>
internal sealed class RetrievalOptions
{
    /// <summary>The longest chunk, in characters. A note longer than this is cut at paragraph, sentence or word ends.</summary>
    [Range(200, 8000)]
    public int ChunkCharacters { get; set; } = 1200;

    /// <summary>Characters each chunk repeats from the end of the one before, so a thought cut in two is found from either side.</summary>
    [Range(0, 1000)]
    public int ChunkOverlap { get; set; } = 150;

    /// <summary>Chunks an answer is grounded in.</summary>
    [Range(1, 20)]
    public int Sources { get; set; } = 5;

    /// <summary>How often the indexing loop embeds notes that changed.</summary>
    [Range(1, 3600)]
    public int IndexIntervalSeconds { get; set; } = 5;

    /// <summary>Notes embedded in one run of the loop.</summary>
    [Range(1, 500)]
    public int BatchSize { get; set; } = 20;

    /// <summary>Waits before each retry of a note the model did not embed. Then the note is marked failed until a reindex.</summary>
    public int[] RetryDelaysSeconds { get; set; } = [10, 60, 300, 1800, 3600];

    /// <summary>Fill the index from the notes at startup when it is empty, so turning retrieval on needs no manual step.</summary>
    public bool IndexWhenEmpty { get; set; } = true;
}
#endif
