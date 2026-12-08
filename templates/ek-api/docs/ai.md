# AI

<!--#if (UseOllama) -->
Chat and summaries from open models running on your own machine with Ollama (MIT), through
Microsoft.Extensions.AI. No key, and no text leaves the box.
<!--#else -->
Chat and summaries from an OpenAI-compatible API (OpenAI, Azure OpenAI, or any service that speaks
the same protocol), through Microsoft.Extensions.AI.
<!--#endif -->
Every call is checked against limits before it is made and recorded, with its tokens and cost,
after it.
<!--#if (UseRag) -->
With retrieval, notes are also embedded into PostgreSQL with pgvector, for finding similar notes
and answering questions from the caller's own notes.
<!--#endif -->

```http
POST /v1/ai/chat            { "messages": [ { "role": "user", "content": "Hello" } ] }
POST /v1/ai/chat/stream     the same, answered as server-sent events while the model writes
POST /v1/notes/{id}/summary
GET  /v1/ai/usage           your tokens today and the app's spending this month, against the limits
<!--#if (UseRag) -->
GET  /v1/notes/similar?q=printer toner
POST /v1/ai/ask             { "question": "What is the guest wifi password?" }
<!--#endif -->
<!--#if (UseAuth) -->
GET  /v1/admin/ai/usage     every model's calls, tokens and cost over a period (permission ai.manage)
<!--#endif -->
<!--#if (UseRag && UseAuth) -->
GET  /v1/admin/ai/index     how many notes the retrieval index holds and how many wait
POST /v1/admin/ai/index/rebuild
<!--#endif -->
```

<!--#if (UseAuth) -->
Only signed-in users call these endpoints, because every call costs money and the limits count
per user.
<!--#else -->
Without sign-in, anyone who reaches the API can make calls that cost money: only the monthly
budget limits them. Put the API behind sign-in or a gateway before you expose it.
<!--#endif -->
<!--#if (UseBilling) -->
They need the plan feature `ai` (`PlanFeatures.Ai`), which the default `pro` and `enterprise`
plans include.
<!--#endif -->

## Running it

<!--#if (UseOllama) -->
`docker compose up -d ollama` starts Ollama. Pull the models once; they stay in the `ollama-data`
volume:

```bash
docker compose exec ollama ollama pull phi4-mini
<!--#if (UseRag) -->
docker compose exec ollama ollama pull nomic-embed-text
<!--#endif -->
```

`phi4-mini` (MIT) answers in a few seconds on a recent CPU; a GPU makes it much faster (see
Ollama's docs for `--gpus all`). Any other model works: pull it and set `Ai:ChatModel`.
<!--#else -->
Set the key in user secrets (never in appsettings), and in `.env` as `AI_KEY` for compose:

```bash
dotnet user-secrets set "Ai:Key" "<your key>" --project src/MyProject.Api
```

`Ai:Endpoint` is `https://api.openai.com/v1`. For Azure OpenAI use your resource's
`https://<name>.openai.azure.com/openai/v1` and a deployment name as the model; any other
OpenAI-compatible service (a local Ollama or vLLM, Groq, OpenRouter, ...) works the same way.
<!--#endif -->

| Setting | Default | What it does |
|---|---|---|
| `Ai:Endpoint` | see above | The OpenAI-compatible address. |
<!--#if (UseOllama) -->
| `Ai:ChatModel` | `phi4-mini` | The model for chat, summaries and answers. |
<!--#else -->
| `Ai:ChatModel` | `gpt-5-mini` | The model for chat, summaries and answers. |
<!--#endif -->
<!--#if (UseRag && UseOllama) -->
| `Ai:EmbeddingModel` | `nomic-embed-text` | The model that turns text into 768 numbers. |
<!--#elif (UseRag) -->
| `Ai:EmbeddingModel` | `text-embedding-3-small` | The model that turns text into vectors, asked for 768 numbers. |
<!--#endif -->
| `Ai:SystemPrompt` | a short instruction | What every chat starts with. |
| `Ai:MaxOutputTokens` | 2048 | The longest answer, and so the most one call can cost. |
| `Ai:Prices:<model>` | | `InputPerMillion` and `OutputPerMillion`, in one currency of your choice. |
| `Ai:Limits:TokensPerUserPerDay` | 200000 | Tokens one user may use per UTC day. 0 is no limit. |
<!--#if (UseTenancy) -->
| `Ai:Limits:TokensPerOrganizationPerMonth` | 5000000 | Tokens one organization may use per month. |
<!--#endif -->
| `Ai:Limits:MonthlyBudget` | 100 | What the whole app may spend per month, in the price currency. |
| `OutboundHttp:Ai` | 180 s, 2 retries | Timeouts and retries of model calls (see `docs/outbound-http.md`). |
| `FeatureManagement:Ai` | true | Turns every AI endpoint off at once, or on for some users first. |

## How a call goes

Code asks for `IChatClient`, never for a provider's SDK. The client it gets is a pipeline
(`AiSetup`):

1. **OpenTelemetry** records a span and token metrics for the call, with the GenAI conventions.
2. **`MeteredChatClient`** checks the limits (`AiUsageMeter.EnsureAllowedAsync`). A used-up limit
   throws `AiLimitExceededException`, which the endpoints answer with 429 and the limit's name.
3. The provider's client sends the request through the outbound HTTP client `Ai`, which allows
   only `Ai:Endpoint`'s host and owns timeouts and retries.
4. Back in `MeteredChatClient`, the usage the provider reported is priced and written to the
   `AiUsage` table, with who made the call and what for (`AiOperations`). A stream is recorded
   when it ends, even when the caller stopped it half way, because the provider charged for it.
   A provider that reported nothing gets an estimate (4 characters a token), marked `Estimated`.

The limits read what is already recorded, so calls made at the same moment can each pass the check
and go over a limit together, by at most `Ai:MaxOutputTokens` each. Treat them as a budget, and
keep a hard spending limit at the provider too.

Streaming answers (`/v1/ai/chat/stream`) are server-sent events: `delta` events with the next piece
of text, then a `usage` event. The limits are checked before the first byte, so a refusal is a
normal 429; a provider that fails mid-stream ends it with an `error` event.

## Prompts and untrusted text

- Callers send only `user` and `assistant` turns; the app's instructions (`Ai:SystemPrompt`, and
  `Prompts` for its own features) always come first and cannot be replaced.
- Text from users that is not their question (a note to summarize, sources for an answer) is
  fenced with `Prompts.Data`, and the instructions tell the model it is data. That makes prompt
  injection harder, never impossible: a note can still talk the model into saying something odd.
- So the model never gets more than the caller may see, and gets no tools. Treat its output as
  untrusted text: escape it before showing it as HTML, never run it.
<!--#if (UseRag) -->

## Retrieval

```text
note saved -> AppEvents -> RetrievalIndexer  -> RetrievalSources row (pending)
                       RetrievalIndexLoop    -> cut into chunks -> embeddings -> RetrievalChunks (vector(768))
question   -> embedding -> nearest chunks of the caller's notes (cosine, HNSW index) -> model -> answer [1] [2]
```

- **Embedding happens in the background.** `RetrievalIndexer` only queues the note; the indexing
  loop embeds queued notes every `Ai:Retrieval:IndexIntervalSeconds`, retries failures
  (`Ai:Retrieval:RetryDelaysSeconds`), and waits out a used-up limit. Saving a note never waits
  for a model, and never fails because one is down. The note's owner is charged for its embeddings.
- **Chunks.** Notes are cut at paragraph breaks, then sentence ends, then spaces, into chunks of at
  most `Ai:Retrieval:ChunkCharacters` that repeat the last `ChunkOverlap` characters of the one
  before. Each chunk is embedded with its note's title.
- **Only the caller's notes.** Every query filters chunks by owner and organization. The HNSW index
  finds nearest neighbours first and filters after, so each query turns on pgvector's iterative
  scans (`hnsw.iterative_scan`) to keep searching until enough chunks pass the filter, with a wider
  search list (`hnsw.ef_search` 100) for better recall.
- **Answers cite their sources.** `/v1/ai/ask` gives the model the nearest `Ai:Retrieval:Sources`
  chunks, numbered, and asks it to answer only from them and cite them like `[1]`. The response
  lists the sources, so a client can link them. With nothing to go on, it says so without a model
  call.
- **The database needs pgvector.** The first migration runs `CREATE EXTENSION vector`, and compose
  and the tests run an image that has it. Azure, AWS and Google's managed PostgreSQL offer the
  extension; enable it there first.
- **Changing the embedding model** changes every vector: rebuild the index
  (`POST /v1/admin/ai/index/rebuild`). A model with a different number of dimensions also needs
  `RetrievalDbContext.Dimensions` and a migration.

The index holds nothing that is not in the notes, so it is always safe to rebuild. When the table
is empty at startup it fills itself (`Ai:Retrieval:IndexWhenEmpty`).
<!--#endif -->

## Tests

The integration tests replace the model with `FakeChatClient` (`tests/.../Ai/FakeAi.cs`), registered
under `AiSetup.ProviderKey`, so the real pipeline (limits, usage, telemetry) runs around a model
that answers at once and says what the test expects. It repeats the prompt it got, which is how
the tests check what reaches the model. A message with `[provider-down]` makes it fail.
<!--#if (UseRag) -->
`FakeEmbeddingGenerator` gives each word a fixed dense vector and a text the sum of its words, so
texts that share words are near each other.
<!--#endif -->

## Going further

- Another provider with its own Microsoft.Extensions.AI package (Anthropic, Google, Ollama's own
  API through OllamaSharp) replaces the keyed `IChatClient` in `AiSetup`; nothing else changes.
- Tool calling (`UseFunctionInvocation()` in the pipeline) lets the model call your code. Give it
  only tools that act as the caller, with the caller's permissions.
- Caching (`UseDistributedCache()`) answers repeated prompts without a call.
