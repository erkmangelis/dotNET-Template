# Supply chain checks on this repository

[OpenSSF Scorecard](https://github.com/ossf/scorecard) runs on every push to `main` and weekly
(`.github/workflows/scorecard.yml`). Each check it scores below 10 shows as one alert under
Security > Code scanning. This page says what the remaining ones mean and what clears them.

Generated projects are not affected by these: they are about this repository's own settings and
history. The template code has its own checks, in every generated project.

| Check | Severity | Why it fires | What clears it |
| --- | --- | --- | --- |
| Branch-Protection | High | `main` has no branch protection rule | A ruleset on `main` in Settings > Rules: block force pushes and deletion, require a pull request and the CI checks. Then re-run Scorecard by hand (rule changes do not start it). |
| Code-Review | High | Pull requests are merged without an approving review | Only a second reviewer clears it. With one maintainer it stays; dismiss it as "won't fix" with that reason. |
| Maintained | High | The repository is less than 90 days old | Time. It clears by itself once the repository is 90 days old and still active. |
| SAST | Medium | Commits on `main` were not checked by a static analysis tool | `.github/workflows/codeql.yml` (added after 1.5.0) checks every pull request. The score counts the last 30 commits, so it rises as new commits land. |
| Fuzzing | Medium | No fuzzing integration | Fuzzing pays off for parsers and native code; the `ek` CLI reads JSON specs with System.Text.Json. Dismiss as "won't fix" unless the CLI grows its own parser. |
| CII-Best-Practices | Low | No OpenSSF Best Practices badge | A self-assessment at [bestpractices.dev](https://www.bestpractices.dev/). Optional. |

A dismissed alert stays dismissed until the finding changes. Alerts from earlier runs that the
newest run no longer reports close by themselves.
