using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace MyProject.Api.IntegrationTests.Ai;

/// <summary>
/// Plays the model, so the tests run without a provider, a key or a network, and know what it says.
/// It answers with the last user message after "Reply: ", reports usage like a provider does, and
/// fails like a provider that is down when a message contains <see cref="FailWord"/>.
/// </summary>
internal sealed class FakeChatClient : IChatClient
{
    public const string Model = "fake-chat";
    public const string FailWord = "[provider-down]";

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var prompt = messages.ToList();
        var answer = Answer(prompt);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
        {
            ModelId = Model,
            Usage = Usage(prompt, answer),
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var prompt = messages.ToList();
        var answer = Answer(prompt);
        foreach (var word in answer.Split(' '))
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, word + " ") { ModelId = Model };
        }

        // Like OpenAI with include_usage: the last update carries the usage and no text.
        yield return new ChatResponseUpdate { ModelId = Model, Contents = [new UsageContent(Usage(prompt, answer))] };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    /// <summary>Tokens the fake reports for a text: one per word, so tests can count them.</summary>
    public static long Tokens(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static string Answer(IReadOnlyList<ChatMessage> prompt)
    {
        var question = prompt.Last(message => message.Role == ChatRole.User).Text;
        if (prompt.Any(message => message.Text.Contains(FailWord, StringComparison.Ordinal)))
        {
            throw new HttpRequestException("The fake provider is down.");
        }

        return $"Reply: {question}";
    }

    private static UsageDetails Usage(IReadOnlyList<ChatMessage> prompt, string answer) => new()
    {
        InputTokenCount = prompt.Sum(message => Tokens(message.Text)),
        OutputTokenCount = Tokens(answer),
    };
}

#if (UseRag)

/// <summary>
/// Plays the embedding model: each word adds to one of the vector's numbers, so texts that share
/// words point the same way and their cosine distance is small. Crude, but it ranks like a real one
/// for the tests' made-up words.
/// </summary>
internal sealed class FakeEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    public const string Model = "fake-embedding";

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var texts = values.ToList();
        var embeddings = new GeneratedEmbeddings<Embedding<float>>(texts.Select(text => new Embedding<float>(Vector(text)) { ModelId = Model }))
        {
            Usage = new UsageDetails { InputTokenCount = texts.Sum(FakeChatClient.Tokens) },
        };
        return Task.FromResult(embeddings);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private static float[] Vector(string text)
    {
        // Each word gets a dense pseudo-random direction, seeded by its FNV-1a hash so it is the same
        // in every run, and a text is the sum of its words: texts that share words point the same way.
        // Dense, like a real model's embeddings: sparse vectors make HNSW's approximate search miss.
        var vector = new float[RetrievalDbContext.Dimensions];
        foreach (var word in text.ToLowerInvariant().Split([' ', '\n', '.', ',', '?', '!'], StringSplitOptions.RemoveEmptyEntries))
        {
            var hash = 2166136261u;
            foreach (var character in word)
            {
                hash = (hash ^ character) * 16777619u;
            }

            var random = new Random((int)hash);
            for (var index = 0; index < vector.Length; index++)
            {
                vector[index] += (float)(random.NextDouble() - 0.5);
            }
        }

        // Never all zeros: cosine distance needs a direction.
        vector[0] += 0.01f;
        return vector;
    }
}
#endif
