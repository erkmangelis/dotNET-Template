# Security scanning

Three security workflows run on every push to `main`, every pull request, and every Monday (new advisories
appear without any change in the code):

| Check | Workflow | Finds | Costs |
| --- | --- | --- | --- |
| Vulnerable packages | `security.yml` | NuGet packages, direct or transitive, with a published advisory | free |
| Secrets | `security.yml` | Keys, tokens and passwords in any commit of the history ([gitleaks](https://github.com/gitleaks/gitleaks)) | free |
| CodeQL | `codeql.yml` | Injection, path traversal, weak crypto and similar flaws in C# and the workflows | free for public repositories; a private one needs GitHub Code Security |

The build itself also fails on a vulnerable package: NuGet audit, on by default, turns advisories into warnings
and `-warnaserror` into errors.

CI (`ci.yml`) adds checks on what is built and running:

| Check | Job | Finds |
| --- | --- | --- |
| Image scan | `container` | Known vulnerabilities in the built image's OS packages and libraries ([Trivy](https://trivy.dev)); fails on high or critical ones that have a fix |
| API scan | `container` | Server errors, missing security headers, error details, cookie flags and similar, on every route of the running API ([OWASP ZAP](https://www.zaproxy.org), passive) |
| API compatibility | `api-compatibility` | Changes in a pull request that break existing clients, from the OpenAPI documents ([oasdiff](https://github.com/oasdiff/oasdiff)) |
| Code coverage | `build` | Which lines the tests run, as a table in the run's summary ([coverlet](https://github.com/coverlet-coverage/coverlet)); a report, not a gate |

## A vulnerable package

```bash
dotnet package list --vulnerable --include-transitive
```

Raise the package's version in `Directory.Packages.props`. For a transitive package (one you do not
reference), add it there with a fixed version and a comment saying why; remove that pin once the
package that pulls it in has caught up.

## A secret was found

Treat it as leaked even if the commit is old or the repository is private: **revoke or rotate it
first**, then remove it from the code (move it to user secrets or `.env`). Rewriting history does
not un-leak it, since clones and forks keep it.

Run the scan yourself before pushing:

```bash
docker run --rm -v "$PWD:/repo" zricethezav/gitleaks:v8.30.1 git /repo --config /repo/.gitleaks.toml --redact
```

A false positive (an example value, a test fixture) goes into the allowlist in `.gitleaks.toml`,
as narrowly as possible: the exact value, or one path.

## An image vulnerability

Most findings are in the base image. Rebuild first: the .NET images get patched often, and
Dependabot proposes the new digest of `mcr.microsoft.com/dotnet/*` each week. Otherwise raise the
package that brings the library, as for a vulnerable NuGet package. Only when neither is possible
yet, and the vulnerable code cannot be reached, add the id to `.trivyignore` with a comment saying
why and until when. Run the scan yourself:

```bash
docker compose build
docker run --rm -v /var/run/docker.sock:/var/run/docker.sock aquasec/trivy:0.77.0 image --severity HIGH,CRITICAL --ignore-unfixed <image>
```

## A ZAP finding

The report is attached to the failed run (`zap-report.html`). A server error (500) is a bug: the
log has its exception. A finding you checked and accept goes in `.zap/rules.tsv` as one line, the
rule id, `IGNORE` and the reason. The scan is passive: it calls each route once with sample values
and inspects the answers, it does not attack the API, so it takes under a minute.

## A breaking API change

`api-compatibility` saves the OpenAPI documents of the pull request and of its base branch (the
test `OpenApi_documents_are_saved_for_the_compatibility_check`) and fails on a change that breaks
existing clients: a removed route or field, a new required parameter, a narrowed type. Put the
change in a new API version instead (see `docs/api.md`), or, before the API has clients, accept it
by merging anyway. Run it yourself:

```bash
OPENAPI_OUTPUT={TempPath}after dotnet test --project tests/Acme.Notes.Api.IntegrationTests --filter-method "*.OpenApi_documents_are_saved_for_the_compatibility_check"
docker run --rm -v {TempPath}:/specs tufin/oasdiff:v1.46.0 breaking /specs/before/v1.json /specs/after/v1.json
```

## Staying on .NET 10

The project targets .NET 10, the long-term support release. Dependabot keeps its packages and
images on 10.x patches and does not propose 11.x, which needs the .NET 11 runtime (see the `ignore`
rules in `.github/dependabot.yml`). Move to a new .NET version on purpose, all at once: `global.json`,
the target framework, the Microsoft and EF Core packages and the base images together.

## CodeQL

Findings appear under the repository's Security tab, Code scanning. Fix the code, or dismiss a
finding there with a reason when it is a false positive. The `security-extended` query suite finds
more than the default and reports a few more false positives.

On a private repository without GitHub Code Security, the CodeQL workflow fails at the upload step.
Delete `codeql.yml` in that case; the other two checks need no plan.

## Also turn on

In the repository's Settings, Security (free for public repositories):

- **Dependabot alerts and security updates**, which open pull requests for vulnerable packages.
- **Secret scanning and push protection**, which blocks a push that contains a known provider's key
  before it reaches GitHub.
- **Private vulnerability reporting**, so people can tell you about a flaw without a public issue.
