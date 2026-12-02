# AGENTS.md

## Build and test

- `dotnet test Empower2Asm.Core.slnf` builds and tests Core anywhere. Use this by default.
- `dotnet build Empower2Asm.sln` also builds the Empower adapter and the CLI, and needs `EmpowerToolkitInteropDir` in a git-ignored `local.props` (see README.md).
- Everything is .NET Framework 4.8, x86. Core must never reference the Empower Toolkit.
- Never commit anything from the Waters Empower Toolkit (`/Toolkit/` is ignored).

## Scope: guard only against what real data holds

Add a check, special case, error message, warning or test for a data problem only when that problem was seen in real data (a database survey, a recorded snapshot, a failed Export Run). If nobody has seen the case, don't handle it, test it or document it: let it fail on its own when it turns up, then handle it from the real case. A case that would be written silently wrong is found by a survey of the database, not by a guard. See ADR 0010.

- The contract of a Site Extension rule, as its glossary entry states it (a Sample Identifier is never blank, a Dilution Factor is positive), is not a guard: it is checked and tested whether or not a violation has been seen. A new contract check needs its glossary entry to state it first.
- When writing code, don't add guards for values that "could" be NaN, negative, empty, out of range or badly encoded unless they have been seen.
- When reviewing, don't ask for such guards. A finding is worth raising only if it says where the case was seen.
- When triaging, close an issue that asks for a guard without evidence as not planned (`wontfix`), to be reopened when a real case turns up.
- Say what a survey of a real database found, without counts or Project names, in the repository and its issues.

## Agent skills

### Issue tracker

Issues live in this repo's GitHub Issues, managed with the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

The five default labels: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: one `CONTEXT.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.
