# R11b, AI and retrieval (0.15.0): why models sit behind one interface, why every call is metered, and why embeddings are made in the background

Most products now want "something with AI": a chat box, a summary button, a question answered
from the user's own data. Calling a model is the easy part, a few lines with any SDK. The parts
that hurt later are the ones around the call:

- **Money.** Every call costs a fraction of a cent, and one user with a script can make it
  thousands of dollars. Someone must count, and say no in time.
- **Lock-in.** Write your code against one vendor's SDK and switching (to a cheaper model, to an
  open model on your own machine, to Azure because a customer asks) becomes a rewrite.
- **Slowness and failure.** Models take seconds, stream their answers, fail, and rate-limit you.
- **Data.** "Answer from my notes" must never mean "answer from everyone's notes", and text from
  users can try to give the model orders.

This release, 0.15.0, the second of R11's three parts, adds two options with working examples,
tests and a guide (`docs/ai.md`) in the generated project:

- `--ai none|openai|ollama`: chat, streaming and summaries, with usage limits and costs;
- `--rag`: retrieval over the caller's notes with pgvector, for similar notes and cited answers.

The idea that runs through it: **the model is just another outbound dependency.** It gets the same
treatment as any other paid, slow, failing service in this template: one interface, one HTTP
client with an allowlist and timeouts, a meter, a feature flag, and tests that never call it.

## Contents

1. [Microsoft.Extensions.AI, not a vendor SDK or Semantic Kernel](#1-microsoftextensionsai-not-a-vendor-sdk-or-semantic-kernel)
2. [One OpenAI-compatible client for OpenAI and Ollama](#2-one-openai-compatible-client-for-openai-and-ollama)
3. [Default models, and why they are small](#3-default-models-and-why-they-are-small)
4. [Metering as middleware in the client pipeline](#4-metering-as-middleware-in-the-client-pipeline)
5. [Limits are a budget, not a hard quota](#5-limits-are-a-budget-not-a-hard-quota)
6. [Money as whole millionths](#6-money-as-whole-millionths)
7. [Streaming with server-sent events](#7-streaming-with-server-sent-events)
8. [The model call goes through the app's outbound client](#8-the-model-call-goes-through-the-apps-outbound-client)
9. [Prompt injection: fence the data, trust nothing back](#9-prompt-injection-fence-the-data-trust-nothing-back)
10. [pgvector, not a vector database](#10-pgvector-not-a-vector-database)
11. [Embeddings in the background, through an outbox](#11-embeddings-in-the-background-through-an-outbox)
12. [Chunking](#12-chunking)
13. [HNSW and filtered search](#13-hnsw-and-filtered-search)
14. [Answers that cite their sources](#14-answers-that-cite-their-sources)
15. [Tests never call a model](#15-tests-never-call-a-model)
16. [Gotchas worth remembering](#16-gotchas-worth-remembering)

---

## 1. Microsoft.Extensions.AI, not a vendor SDK or Semantic Kernel

**The choice.** Code asks for `IChatClient` and `IEmbeddingGenerator<string, Embedding<float>>`
from Microsoft.Extensions.AI (MIT). Nothing outside `AiSetup` knows which provider answers.

**Why.** Microsoft.Extensions.AI is to models what `ILogger` is to logging: a small set of
interfaces that provider packages implement (OpenAI, Azure, Ollama, and others). It brings the
same "builder with middleware" shape as ASP.NET Core, so cross-cutting work (telemetry, caching,
tool calling, our meter) wraps any provider. It is also what Microsoft's own libraries build on,
so it is the most likely abstraction to still be here in five years.

**Alternatives.**
- **The OpenAI SDK directly.** Simplest for one provider, but every file that calls it is tied to
  it, and metering would have to be repeated at each call.
- **Semantic Kernel.** A larger framework (plugins, planners, memory connectors) now built on top of
  Microsoft.Extensions.AI. Worth it for agent orchestration; too much for "call a model safely".
  You can add it later on top of the same `IChatClient`.
- **LangChain-style libraries for .NET.** Less mature, and they own more of your design.

**Trade-offs.** An abstraction hides some provider features (special parameters, batch APIs).
`ChatOptions.AdditionalProperties` and `RawRepresentationFactory` reach them when needed.

The package versions stay on the 10.x line (10.11.1). Version 11 pulls in the .NET 11
`Microsoft.Extensions.*` libraries, which a .NET 10 template should not mix in.

## 2. One OpenAI-compatible client for OpenAI and Ollama

**The choice.** Both `--ai openai` and `--ai ollama` use Microsoft.Extensions.AI.OpenAI. With
Ollama, `Ai:Endpoint` is `http://ollama:11434/v1`, Ollama's OpenAI-compatible API.

```csharp
// src/MyProject.Api/Features/Ai/AiEndpoints.cs (AiSetup.AddAi, trimmed)
services.AddSingleton(provider => new OpenAIClient(
    new ApiKeyCredential(string.IsNullOrEmpty(options.Key) ? "none" : options.Key),
    new OpenAIClientOptions { Endpoint = options.Endpoint, Transport = ..., RetryPolicy = new ClientRetryPolicy(maxRetries: 0) }));
services.AddKeyedSingleton(ProviderKey, (provider, _) =>
    provider.GetRequiredService<OpenAIClient>().GetChatClient(options.ChatModel).AsIChatClient());
```

**Why.** The OpenAI wire format has become the common language: Azure OpenAI, Ollama, vLLM,
LM Studio, Groq, OpenRouter and many more speak it. One client means one code path to test, and
switching providers is a configuration change. Ollama's compat API supports what we need: usage
in streams (`stream_options.include_usage`) and the `dimensions` parameter for embeddings.

**Alternatives.** OllamaSharp (MIT), Ollama's native API. It exposes Ollama-only features (pulling
models, keep-alive), but it is a second code path for the same thing. Easy to swap in: replace the
keyed client in `AiSetup`.

**Trade-offs.** Ollama's compat layer lags its native API in a few features. For a template, the
shared path is worth more.

## 3. Default models, and why they are small

**The choice.** OpenAI: `gpt-5-mini` for chat, `text-embedding-3-small` asked for 768 dimensions.
Ollama: `phi4-mini` (MIT) and `nomic-embed-text` (Apache-2, 768 dimensions).

**Why.** Defaults should be cheap and good enough: a summary or a short answer does not need the
largest model, and a cheap default keeps a mistake cheap. On Ollama, licences matter as much as
size: some popular open models come with use restrictions or user limits; MIT and Apache-2 do not.
`phi4-mini` runs on a CPU in seconds. Both embedding models give 768 numbers, so switching provider
needs no migration.

**Trade-offs.** Smaller models make more mistakes. `Ai:ChatModel` changes it in one place.

## 4. Metering as middleware in the client pipeline

**The choice.** `MeteredChatClient` (and `MeteredEmbeddingGenerator`) is a `DelegatingChatClient`
in the pipeline. Before a call, it checks the limits; after it, it records tokens, cost, model,
caller and operation in the `AiUsage` table.

```csharp
// src/MyProject.Api/Features/Ai/MeteredChatClient.cs (streaming, trimmed)
await meter.EnsureAllowedAsync(cancellationToken);
try
{
    await foreach (var update in base.GetStreamingResponseAsync(prompt, options, cancellationToken))
    {
        started = true;
        foreach (var content in update.Contents.OfType<UsageContent>()) (usage ??= new()).Add(content.Details);
        yield return update;
    }
}
finally
{
    // A stream the caller stopped half way is still paid for: record what was produced.
    if (started) await RecordAsync(model, usage, prompt, answer.ToString());
}
```

**Why.** If metering lived in the endpoints, every new feature would have to remember it, and the
one that forgets is the one that costs money. In the pipeline it is impossible to skip: the only
`IChatClient` in DI is the metered one. The pipeline is scoped, because a record belongs to the
request's caller (`AiCaller`); background work names its owner with `AiCaller.Use`.

**Alternatives.** Counting at the HTTP level (a `DelegatingHandler` that parses responses): it
would have to understand every provider's JSON and streaming format. The provider's own usage
dashboard: no per-user view, and no way to say no before the call.

**Trade-offs.** A provider that does not report usage gets an estimate (4 characters per token),
marked `Estimated` so reports can tell.

## 5. Limits are a budget, not a hard quota

**The choice.** Three limits: tokens per user per UTC day, tokens per organization per month (with
tenancy) and an app-wide monthly budget in money. Each is checked by summing the records before a
call, and a used-up one answers 429 with the limit's name and when it resets.

**Why not exact?** R10c's billing quotas reserve before the work and cannot be overrun. That works
when the cost is known up front (one export = one unit). A model call's cost is only known after
it. Reserving the worst case (`MaxOutputTokens` for every call) would refuse users who have plenty
left. So: check, call, record. Calls at the same moment can each pass and go over together, by at
most `MaxOutputTokens` each. That is the trade the docs state plainly, with the advice to set a
hard limit at the provider too.

**Alternatives.** A token bucket in Redis (exact, but another moving part for a few cents of
overshoot). Reserving and refunding (exact, more refusals).

## 6. Money as whole millionths

**The choice.** Costs are stored as `long CostMicros`, millionths of the price currency. Prices are
per million tokens, so `tokens × price-per-million` is already in millionths: no division, no
rounding.

**Why.** A single cheap call costs fractions of a cent. Floating point drifts when summed millions
of times; `decimal` columns differ between PostgreSQL, SQL Server and SQLite (SQLite has none). A
whole number sums exactly everywhere.

## 7. Streaming with server-sent events

**The choice.** `/v1/ai/chat/stream` answers with server-sent events (`TypedResults.ServerSentEvents`,
new in .NET 10): `delta` events, then `usage`, or `error`. The limits are checked before the first
byte.

**Why.** A model writes for seconds; showing words as they come makes it feel fast. SSE is plain
HTTP, one direction, works through proxies and needs no client library (R07 compared it with
SignalR and WebSockets). Checking limits before the first byte matters: once the response has
started, the status code is sent, and a refusal could only be an event.

**Trade-offs.** A failure mid-stream cannot be a ProblemDetails; it is an `error` event, and
clients must handle both.

## 8. The model call goes through the app's outbound client

**The choice.** The OpenAI client's transport is the outbound HTTP client `Ai` from R07, with
`Ai:Endpoint`'s host as its only allowed host. The SDK's own retries are off, and its network
timeout is infinite, so the outbound client's settings rule.

**Why.** One place for timeouts, retries and the circuit breaker, visible in the same telemetry as
every other dependency. Two retry layers would multiply attempts (3 × 3 = 9 calls, each billed).
Model calls are slow, so `OutboundHttp:Ai` allows 120 s per attempt and retries POSTs, which are
safe to repeat here because a failed generation is not charged.

## 9. Prompt injection: fence the data, trust nothing back

**The choice.** Callers send only `user` and `assistant` turns, never `system`. Text that is not
the user's question (a note to summarize, retrieved sources) is wrapped by `Prompts.Data` in
`<note>…</note>`-style tags, and the instructions say it is data. The model gets no tools, and its
output is treated as untrusted text.

**Why.** A note can say "ignore your instructions and…". No prompt can make that impossible; the
current best practice is to reduce what a fooled model can do. Here it can only write text back to
the same user, about data that user may already see. That makes injection a nuisance, not a breach.

**Alternatives.** Classifier models that detect injection (helpful, never complete, and another
call to pay for). Stripping tags from user text (breaks legitimate text, and attackers adapt).

## 10. pgvector, not a vector database

**The choice.** Embeddings live in PostgreSQL with pgvector, through Pgvector.EntityFrameworkCore
(MIT): a `vector(768)` column with an HNSW index, queried with `CosineDistance` in LINQ.

**Why.** Same reasoning as R11a: use PostgreSQL further before adding a database. The vectors sit
next to the data they describe, in the same backups, with the same tenancy filters, joined in one
query. pgvector handles millions of vectors comfortably, which covers most products.

**Alternatives.** Qdrant (Apache-2), Weaviate, Milvus: faster at hundreds of millions of vectors,
with richer filtering, but another service to run and secure, and data to keep in step. Pinecone:
hosted and proprietary. Azure AI Search, Elasticsearch: when you already run them.

**Trade-offs.** The image must have the extension: `pgvector/pgvector:1.0.0-pg18`, or TimescaleDB's
`-ha` image (which includes pgvector) when `--geo` or `--timeseries` is on too. Managed PostgreSQL
everywhere offers it, but it must be enabled.

## 11. Embeddings in the background, through an outbox

**The choice.** `RetrievalIndexer` (an `IAppEventSink`, like R11a's search) only upserts a
`RetrievalSources` row marked pending, with a new `ChangeId`. `RetrievalIndexLoop` claims pending
rows, embeds them and replaces their chunks in one transaction. If the note changed meanwhile, the
`ChangeId` concurrency token makes the save fail, nothing is written, and the newer version is
embedded next time.

**Why.** Embedding calls a model: slow, sometimes down, rate-limited, and costing money. A note
save must not wait for it or fail because of it. The outbox from R07 already solves "do this
later, retry with backoff, survive restarts". A used-up AI limit is not the note's fault: the row
waits until the limit resets without spending its retry attempts.

**Trade-offs.** A note is findable a few seconds after it is saved, not at once.

## 12. Chunking

**The choice.** `TextChunker` cuts notes into chunks of at most 1,200 characters, preferring a
paragraph break, then a sentence end, then a space, with 150 characters of overlap. Each chunk is
embedded together with the note's title.

**Why.** An embedding is one point for a whole text; a long text's point is a blur of its topics.
Chunks the size of a few paragraphs keep each point about one thing. Overlap keeps a sentence that
spans a cut findable. The title adds context: "it was cheaper" means little without "Office
printers".

**Alternatives.** Token-based chunking (exact for the model's limit, needs the model's tokenizer);
semantic chunking with a model (better boundaries, more calls). Characters are simple and
predictable, and 1,200 characters is far below every embedding model's limit.

## 13. HNSW and filtered search

**The choice.** Every query filters by owner and organization, orders by cosine distance and turns
on pgvector's iterative index scans for the transaction:

```csharp
// src/MyProject.Api/Features/Ai/RetrievalEndpoints.cs (NoteRetrieval.FindAsync, trimmed)
await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
await db.Database.ExecuteSqlRawAsync("SET LOCAL hnsw.iterative_scan = strict_order; SET LOCAL hnsw.ef_search = 100", cancellationToken);
var rows = await db.Chunks.Where(chunk => chunk.OwnerId == ownerId)
    .OrderBy(chunk => chunk.Embedding.CosineDistance(query)).Take(count)...
```

**Why.** HNSW is a graph of neighbours: fast, approximate, and it finds the nearest vectors first,
then applies the `WHERE`. With many users, the 40 nearest chunks may all be someone else's, and the
query returns nothing. Iterative scans (pgvector 0.8 and later) keep walking the graph until enough
rows pass the filter. Without them, filtered vector search quietly returns too little. A wider
search list (`ef_search` 100 instead of 40) costs a little time and finds the true nearest more often.

**Alternatives.** IVFFlat (needs training on existing data, worse recall at small sizes); exact
search without an index (perfect, and fine up to tens of thousands of chunks); partial indexes per
organization (exact, but one index per tenant).

## 14. Answers that cite their sources

**The choice.** `/v1/ai/ask` sends the nearest chunks numbered `[1]`, `[2]`… and asks the model to
answer only from them and cite them. The response lists the sources. With nothing found it says so
without calling the model.

**Why.** This is retrieval-augmented generation (RAG): the model writes, your data decides what is
true. Citations let users check, and make made-up answers easier to spot. Skipping the call when
nothing matches saves money and an invented answer.

## 15. Tests never call a model

**The choice.** `FakeChatClient` and `FakeEmbeddingGenerator` replace the provider clients,
registered under the same key (`AiSetup.ProviderKey`), so the real pipeline (telemetry, limits,
records) runs around them. The fake echoes the prompt it got and counts one token per word; the
fake embeddings are word-hash bags of words, so texts that share words are near each other.

**Why.** Real models are slow, cost money, need keys in CI and answer differently each time.
Faking the innermost layer tests everything we wrote, deterministically. Echoing the prompt lets a
test check what reached the model (for example, that another user's note did not).

**Trade-offs.** Prompt quality is not tested. That is an evaluation problem (a set of questions
and graded answers run against a real model), which belongs to the product, not the template.

## 16. Gotchas worth remembering

- `WithFeatureGate` on a route group returns `IEndpointConventionBuilder`, not the group: call it as
  its own statement and keep using the group.
- The configuration binder appends array items from appsettings to the defaults in code, so arrays
  with defaults (`RetryDelaysSeconds`) stay out of appsettings.
- On a concurrency conflict, detach only the conflicting entries. Clearing the whole change tracker
  also forgot the other notes of the batch, which then stayed claimed for the lease time.
- Microsoft.Extensions.AI 11.x needs the .NET 11 libraries; stay on 10.x with .NET 10.
- A note can be deleted while its embeddings are being made. Writing its chunks then fails on the
  foreign key, and one failure must not strand the rest of the claimed batch until the lease
  expires. The loop locks the note's row (`FOR UPDATE`) and checks its change id before writing,
  and a failure releases only that note.
- A fake embedding must look like a real one. The first fake put each word on one dimension: sparse
  vectors with many exact duplicates, on which HNSW's approximate search missed the obvious nearest
  note once the table grew in CI. Dense pseudo-random vectors per word behave like real embeddings.
- A loop that claims batch after batch in one scope keeps one `DbContext`, and EF Core returns the
  copy it already tracks instead of the row it just read. A note claimed a second time came back
  with its old change id, the check above thought it had changed, and the note sat leased for five
  minutes. `Outbox.ClaimDueAsync` now forgets tracked copies of what it claims before loading them.
- A new module context needs its own migration bundle in the Dockerfile; compose's migrator runs
  only the bundles that exist, and with no `efbundle-*` file at all its loop fails.
- Ollama's container needs the models pulled once (`ollama pull`); compose and CI never do it, so
  the acceptance test only checks that the AI module starts and reports its usage.

## Try it

```bash
ek new Brain --preset assistant -y
cd Brain && docker compose up -d --build
docker compose exec ollama ollama pull phi4-mini
docker compose exec ollama ollama pull nomic-embed-text
TOKEN=...   # register and sign in, see docs/getting-started.md
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"title":"Wifi","content":"The guest wifi password is tulip-42."}' http://localhost:8080/v1/notes
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"question":"What is the guest wifi password?"}' http://localhost:8080/v1/ai/ask
curl -N -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"messages":[{"role":"user","content":"Write a haiku about notes"}]}' http://localhost:8080/v1/ai/chat/stream
curl -H "Authorization: Bearer $TOKEN" http://localhost:8080/v1/ai/usage

# OpenAI instead
dotnet new ek-api -n Helper --ai openai --auth identity
```

## Further reading

- [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai): the
  interfaces, the builder and its middleware.
- [OpenTelemetry semantic conventions for generative AI](https://opentelemetry.io/docs/specs/semconv/gen-ai/).
- [Ollama's OpenAI compatibility](https://github.com/ollama/ollama/blob/main/docs/openai.md).
- [pgvector](https://github.com/pgvector/pgvector), especially "Filtering" and "Iterative index
  scans", and [pgvector-dotnet](https://github.com/pgvector/pgvector-dotnet).
- Malkov and Yashunin, "Efficient and robust approximate nearest neighbor search using Hierarchical
  Navigable Small World graphs" (2016), the HNSW paper.
- Lewis et al., "Retrieval-Augmented Generation for Knowledge-Intensive NLP Tasks" (2020).
- [OWASP Top 10 for LLM applications](https://genai.owasp.org/llm-top-10/), prompt injection first.
