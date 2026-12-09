using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Ai;

/// <summary>
/// Middleware around the app's <see cref="IChatClient"/>: it checks the limits before each call and
/// records what the call used after it, streaming or not. Because it sits in the client pipeline
/// (see <see cref="AiSetup"/>), no code that asks a model can forget either step.
/// </summary>
internal sealed class MeteredChatClient(IChatClient inner, AiUsageMeter meter, IOptions<AiOptions> settings) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var prompt = messages as IReadOnlyCollection<ChatMessage> ?? [.. messages];
        await meter.EnsureAllowedAsync(cancellationToken);
        var response = await base.GetResponseAsync(prompt, options, cancellationToken);
        await RecordAsync(response.ModelId, response.Usage, prompt, response.Text);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var prompt = messages as IReadOnlyCollection<ChatMessage> ?? [.. messages];
        await meter.EnsureAllowedAsync(cancellationToken);
        string? model = null;
        UsageDetails? usage = null;
        var answer = new StringBuilder();
        var started = false;
        try
        {
            await foreach (var update in base.GetStreamingResponseAsync(prompt, options, cancellationToken))
            {
                started = true;
                model ??= update.ModelId;
                // The provider reports usage in the last update; OpenAI-compatible servers only when
                // asked, which the OpenAI client does for every stream.
                foreach (var content in update.Contents.OfType<UsageContent>())
                {
                    (usage ??= new UsageDetails()).Add(content.Details);
                }

                answer.Append(update.Text);
                yield return update;
            }
        }
        finally
        {
            // A stream the caller stopped half way is still paid for: record what was produced.
            if (started)
            {
                await RecordAsync(model, usage, prompt, answer.ToString());
            }
        }
    }

    private Task<AiUsageSummary> RecordAsync(string? model, UsageDetails? usage, IReadOnlyCollection<ChatMessage> prompt, string answer)
    {
        model ??= settings.Value.ChatModel;
        if (usage is { InputTokenCount: { } input, OutputTokenCount: { } output })
        {
            return meter.RecordAsync(model, input, output, estimated: false);
        }

        return meter.RecordAsync(model, TokenEstimate.Of(prompt.Sum(message => message.Text.Length)), TokenEstimate.Of(answer.Length), estimated: true);
    }
}
#if (UseRag)

/// <summary>The same for the embedding generator: limits before, usage after.</summary>
internal sealed class MeteredEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, AiUsageMeter meter, IOptions<AiOptions> settings)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var texts = values as IReadOnlyCollection<string> ?? [.. values];
        await meter.EnsureAllowedAsync(cancellationToken);
        var embeddings = await base.GenerateAsync(texts, options, cancellationToken);
        var model = embeddings.FirstOrDefault()?.ModelId ?? settings.Value.EmbeddingModel;
        if (embeddings.Usage is { InputTokenCount: { } input })
        {
            await meter.RecordAsync(model, input, 0, estimated: false, AiOperations.Embedding);
        }
        else
        {
            await meter.RecordAsync(model, TokenEstimate.Of(texts.Sum(text => text.Length)), 0, estimated: true, AiOperations.Embedding);
        }

        return embeddings;
    }
}
#endif

/// <summary>Tokens from characters when a provider reports none: about four characters of English text per token.</summary>
internal static class TokenEstimate
{
    public static long Of(long characters) => (characters + 3) / 4;
}
