# R12b, docs and agent guidance (0.18.0): writing for the next reader, person or agent

R12a gave the project its public name. Before 1.0 puts it on nuget.org, a stranger has to be able to
answer three questions without asking anyone: *what does it do*, *how do I keep my project current*,
and *why was it built this way*. Generated projects have a fourth reader that did not exist when the
template started: the coding agent that will make most of the edits. This release, 0.18.0, the
second of R12's three parts, writes for both.

- **For people:** a feature catalogue with a status for every row, an option-to-guide index,
  architecture decision records, an upgrade guide, an adoption guide for existing projects, and the
  maintainers' conventions.
- **For agents:** `AGENTS.md` per area instead of one long file, workflow recipes, a task handoff
  folder, a GitHub Copilot adapter next to the Claude one, and a unit test that keeps all of it true.

The idea that runs through it: **documentation that can be checked stays true; the rest drifts.**
Where a doc could be generated or tested, it is.

## Contents

1. [A catalogue with statuses, not a feature list](#1-a-catalogue-with-statuses-not-a-feature-list)
2. [Decision records after the fact](#2-decision-records-after-the-fact)
3. [Upgrade notes per version, not a migration guide per release](#3-upgrade-notes-per-version-not-a-migration-guide-per-release)
4. [Adoption by hand, in mergeable steps](#4-adoption-by-hand-in-mergeable-steps)
5. [Scoped AGENTS.md files](#5-scoped-agentsmd-files)
6. [Workflows and handoffs as files](#6-workflows-and-handoffs-as-files)
7. [Adapters: import where you can, copy and test where you cannot](#7-adapters-import-where-you-can-copy-and-test-where-you-cannot)
8. [Testing guidance like code](#8-testing-guidance-like-code)
9. [Gotchas worth remembering](#9-gotchas-worth-remembering)

---

## 1. A catalogue with statuses, not a feature list

**The choice.** [docs/catalogue.md](../catalogue.md) lists all 157 rows of the original feature
plan (F001–F136 and X01–X21) with a status (Option, Built in, Repository, Project, Planned, Not
planned), where it lives, and the release that added it.

**Why.** A feature list only says what exists, so a reader cannot tell "missing" from "never
intended". A status per row answers that, and the "Project" status says plainly which things a
template cannot do for you (your domain model, your production secrets). Keeping the plan's ids
lets anyone trace a row back to why it was asked for.

**Alternatives.** A feature matrix in the README (too long to keep there), or GitHub issues per
feature (good for planned work, poor as a reference). The catalogue is also what the adoption guide
uses as a checklist.

**Trade-off.** It is a hand-maintained table. The conventions make updating it part of every release
that adds a feature; a test could check that every option in `catalog/modules.json` appears in it,
and that is a candidate for later.

## 2. Decision records after the fact

**The choice.** Thirteen [architecture decision records](../decisions/README.md) in the
Nygard format (context, decision, consequences), each a page or less, linking to the learning doc
that argues it at length.

**Why both ADRs and learning docs.** They answer different questions. A learning doc is a release's
story, long, written to teach. An ADR is one decision, short, written to be found when someone wants
to reverse it. "Why OpenTofu and not Terraform?" should take thirty seconds to answer, not a search
through R11c.

**Writing them late.** Most were decided in earlier releases and written now. That is honest only
if the dates and the reasoning are the ones at the time, so each ADR carries the date the decision
was made and links to the learning doc written then. From now on, a release that makes a binding choice adds its
ADR in the same pull request.

## 3. Upgrade notes per version, not a migration guide per release

**The choice.** [docs/upgrading.md](../upgrading.md) explains how to run `ek update` and then has a
table: for each version, what might need something from you. Most rows are "No action".

**Why.** `ek update` already does the mechanical part. What a person needs is the short list of
changes the merge cannot judge: a response field clients may reject, a package pin, an interface
their own code must now implement. Saying "No action" explicitly is useful: it is the answer to the
question people actually ask.

**Rejected.** A long guide per release, written like a migration manual. It would repeat the
changelog and bury the two lines that matter.

## 4. Adoption by hand, in mergeable steps

**The choice.** [docs/adoption.md](../adoption.md) brings an existing service up to the baseline in
eight ordered pull requests, without `template-origin.json` and without `ek update`.

**Why not make `ek update` adopt projects.** `ek update` works because it compares two generations
of the *same* template with the same options and applies the difference. An existing project was not
generated, so there is no "before" to compare with; pretending there is would produce a huge diff
of files the project never had. Copying from a reference project is less clever and much easier to
review.

**Gradual rollout.** The guide's main idea is that a policy reaches an old codebase in two moves:
first it applies to new code (warnings visible, the worst rules lowered to suggestions), then the
backlog shrinks one rule per pull request. A step that breaks the build on day one gets reverted;
a step that only stops things getting worse gets kept.

## 5. Scoped AGENTS.md files

**The choice.** The root `AGENTS.md` keeps the project-wide rules and a list of the scoped files;
`tests/`, `Data/`, `src/Modules/`, `deploy/` and `monitoring/` get their own `AGENTS.md`, each only
present when the option that creates the folder is on.

**Why.** Agents read guidance into a limited context. A rule about Helm values is noise while
someone fixes a test, and a long file gets skimmed by agents the way it does by people. AGENTS.md is
read from the root and from the folders the agent works in (Claude Code loads a nested one when it
reads files there; GitHub Copilot's agents do the same), so splitting by folder puts each rule where
it is used.

**Trade-off.** More files to keep in step with the code. Section 8 is the answer to that.

## 6. Workflows and handoffs as files

**The choice.** `.ai/workflows/` holds recipes for the tasks agents are asked to do most:
add a feature, add a migration, review a change. `.ai/tasks/` holds handoffs, one file per
unfinished task, with a fixed format (goal, changed, checked, left).

**Why recipes.** A recipe names the project's real steps: which folder a feature goes in, which
script makes a migration, what to run before stopping. Without one, an agent invents a plausible
process from general knowledge, which is where most "it compiled but it is wrong here" mistakes come
from.

**Why handoffs in the repository.** Agent sessions end; chat history is not shared between tools or
people. A handoff file travels with the branch, is reviewed with it, and is deleted when the work
is done. The format asks for what was *checked*, failures included, because a summary that only says
what was done invites the next session to trust it.

**Rejected.** Tool-specific features (custom commands, prompt files) as the only place for
recipes. They are useful, but they work in one tool. Plain markdown works in all of them, and an
adapter can point to it.

## 7. Adapters: import where you can, copy and test where you cannot

**The choice.** `--agents` gains `copilot` and `all`. `claude` adds a `CLAUDE.md` that imports
`AGENTS.md` (`@AGENTS.md`). `copilot` adds `.github/copilot-instructions.md`, which points to
`AGENTS.md` and repeats the commands, and `.github/instructions/*.instructions.md` with `applyTo`
globs, each a word-for-word copy of the matching scoped `AGENTS.md`.

**Why copies for Copilot.** Copilot's instruction files have no import, and not every Copilot
surface reads nested `AGENTS.md` files; path-specific instruction files with `applyTo` are the form
they all support. So the text has to be duplicated. Duplication is safe when a test fails the
moment the copies differ ([ADR 0013](../decisions/0013-agentsmd-is-the-source-of-agent.md)).

**Why not more tools.** Cursor, Codex and a growing list of other agents read `AGENTS.md` directly, so `shared`
already covers them. An adapter is only worth adding for a tool that needs a different file.

## 8. Testing guidance like code

**The choice.** Every generated project with agent guidance has `AgentGuidanceTests` in its unit
tests. It fails when:

- a guidance file names a path (in backticks or as a link) that does not exist;
- a scoped `AGENTS.md` is not listed in the root one;
- `CLAUDE.md` imports a file that does not exist;
- a Copilot instruction file is not an exact copy of its `AGENTS.md`;
- `copilot-instructions.md` gives different commands from `AGENTS.md`.

**Why.** Wrong guidance is worse than none: an agent follows it confidently. The most common way
guidance goes wrong is quietly, when a folder is renamed and the doc is not. A test that runs with
every build catches that in the pull request that causes it.

**Limits.** The test checks that the paths and copies are right, not that the advice is good. It
skips paths with placeholders (`<Feature>`) and lines inside code blocks, which are examples.

## 9. Gotchas worth remembering

- **The acceptance script's leftover check reads the test too.** A static list of folder names in
  `AgentGuidanceTests` included `keycloak`, which made a project without OpenID Connect look as if
  it had sign-in code left over. The test now builds its folder list from what exists.
- **Analyzer naming rules apply to tests.** Private static fields need the `_` prefix (IDE1006),
  and CI treats that as an error.
- **A Copilot copy is generated, not written.** After changing a scoped `AGENTS.md` in the template,
  copy it into `.github/instructions/` with its front matter; the template test
  `Copilot_path_instructions_in_the_template_repeat_their_AGENTS_md` fails otherwise.

## Try it

```bash
dotnet new ek-api -n Garage --db postgres --helm true --agents all
cd Garage
ls AGENTS.md */AGENTS.md src/*/Data/AGENTS.md .ai/workflows .github/instructions
mv deploy infra                                  # break a path the guidance names
dotnet test tests/Garage.Api.UnitTests     # AgentGuidanceTests fails, naming the paths
```

## Further reading

- [AGENTS.md](https://agents.md/), the shared format.
- [How Claude Code reads CLAUDE.md and imports](https://code.claude.com/docs/en/memory).
- [Custom instructions for GitHub Copilot](https://docs.github.com/copilot/customizing-copilot/adding-repository-custom-instructions-for-github-copilot),
  including path-specific `.instructions.md` files.
- [Documenting architecture decisions](https://cognitect.com/blog/2011/11/15/documenting-architecture-decisions),
  Michael Nygard's original ADR post.
