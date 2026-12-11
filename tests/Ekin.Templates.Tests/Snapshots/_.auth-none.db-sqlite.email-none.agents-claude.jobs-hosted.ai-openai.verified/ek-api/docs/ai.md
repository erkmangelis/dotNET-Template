# AI

Chat and summaries from an OpenAI-compatible API (OpenAI, Azure OpenAI, or any service that speaks
the same protocol), through Microsoft.Extensions.AI.
Every call is checked against limits before it is made and recorded, with its tokens and cost,
after it.

```http
POST /v1/ai/chat            { "messages": [ { "role": "user", "content": "Hello" } ] }
POST /v1/ai/chat/stream     the same, answered as server-sent events while the model writes
POST /v1/notes/{id}/summary
GET  /v1/ai/usage           your tokens today and the app's spending this month, against the limits
```

Without sign-in, anyone who reaches the API can make calls that cost money: only the monthly
budget limits them. Put the API behind sign-in or a gateway before you expose it.

## Running it

Set the key in user secrets (never in appsettings), and in `.env` as `AI_KEY` for compose:

```bash
dotnet user-secrets set "Ai:Key" "<your key>" --project src/Acme.Notes.Api
```

`Ai:Endpoint` is `https://api.openai.com/v1`. For Azure OpenAI use your resource's
`https://<name>.openai.azure.com/openai/v1` and a deployment name as the model; any other
OpenAI-compatible service (a local Ollama or vLLM, Groq, OpenRouter, ...) works the same way.

| Setting | Default | What it does |
|---|---|---|
| `Ai:Endpoint` | see above | The OpenAI-compatible address. |
| `Ai:ChatModel` | `gpt-5-mini` | The model for chat, summaries and answers. |
| `Ai:SystemPrompt` | a short instruction | What every chat starts with. |
| `Ai:MaxOutputTokens` | 2048 | The longest answer, and so the most one call can cost. |
| `Ai:Prices:<model>` | | `InputPerMillion` and `OutputPerMillion`, in one currency of your choice. |
| `Ai:Limits:TokensPerUserPerDay` | 200000 | Tokens one user may use per UTC day. 0 is no limit. |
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

## Tests

The integration tests replace the model with `FakeChatClient` (`tests/.../Ai/FakeAi.cs`), registered
under `AiSetup.ProviderKey`, so the real pipeline (limits, usage, telemetry) runs around a model
that answers at once and says what the test expects. It repeats the prompt it got, which is how
the tests check what reaches the model. A message with `[provider-down]` makes it fail.

## Going further

- Another provider with its own Microsoft.Extensions.AI package (Anthropic, Google, Ollama's own
  API through OllamaSharp) replaces the keyed `IChatClient` in `AiSetup`; nothing else changes.
- Tool calling (`UseFunctionInvocation()` in the pipeline) lets the model call your code. Give it
  only tools that act as the caller, with the caller's permissions.
- Caching (`UseDistributedCache()`) answers repeated prompts without a call.
