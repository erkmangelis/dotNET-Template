# Local development with .NET Aspire

`src/Acme.Notes.AppHost` is a [.NET Aspire](https://aspire.dev) AppHost (MIT licence). It starts the
apps and their dependencies for local development and opens a dashboard with their logs, traces and
metrics. It is not deployed: production runs from `compose.yaml` (see `docs/deployment.md`).

```bash
dotnet run --project src/Acme.Notes.AppHost
```

Docker must be running. The console prints the dashboard's login link.

What it starts:

- `api`: the API, in Development. Aspire waits for `/health/ready` before it marks it healthy.

The apps send telemetry to the dashboard because Aspire sets `OTEL_EXPORTER_OTLP_ENDPOINT`, which
`Infrastructure/Observability.cs` already honours; no Aspire package is added to the apps.

The AppHost runs with `dotnet run` and the dashboard and orchestrator packages from NuGet, so the
Aspire CLI is optional. It is a plain `Microsoft.NET.Sdk` project (Aspire 17 retired the
`Aspire.AppHost.Sdk`), and it starts the apps by path with `AddDotnetProject`, so it holds no
project references. Keep every `Aspire.Hosting.*` package in `Directory.Packages.props` on one version.
