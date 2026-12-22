# Instructions for a task agent

This file is read by every agent that works one backlog task. The message that started you names
your task, your worktree and anything specific to the file. Everything below applies to you.

## Where you work

- You work in the git worktree named in your message, on its own branch (`task/<id>`). Work only
  inside that folder, commit on that branch, and do not push, switch branches or touch any other
  folder. Use the shell (Bash) for every command, and run each command from inside the worktree.
- Never use `git stash`.
- **Leave the machine as you found it** (see AGENTS.md): never run `dotnet build-server shutdown`,
  leave no process running (also no background command that waits for input), and keep temporary
  scripts and files in a folder of your own under the system temp directory, named after your task.
  Delete it before you report.
- Never modify anything under `tests/`.

## What to read, in this order

1. `AGENTS.md`
2. `docs/refactoring/PLAYBOOK.md`, in full, including the "Changes to this playbook" table. It
   changes between rounds; read the current text, not what you remember.
3. Your task file (`docs/refactoring/tasks/<id>-*.md`).

## How you work

- Follow the task file and the playbook exactly: apply its recipes exactly as written. In phase 2
  (from 2026-12-11) the catalogue grows. When a finding, or a blocker that recurs, has no recipe, you
  may add a recipe or an amendment as the playbook's *Growing the catalogue* says: in its own
  `playbook: add Recipe <code> - <name>` commit before the step that uses it, with a row in *Changes
  to this playbook* and the 20,000-input comparison it asks for. A change you cannot write up that
  way is not yours to make: report it as a candidate. The three rules, the prohibitions and the
  verification loop stay the owner's.
- Older task files and reports name rules 7 and 10 to 17 of Recipe E. They are now the recipes ET,
  CI, SS, CX, XL, PO, XR, EH and OR, unchanged (the table in Recipe E). Use the codes.
- Every refactor commit ends with a `Recipe: <code>` trailer, one line per recipe when a commit
  applies two.
- The measuring scripts (`codehealth_check.py`) go through the CodeScene MCP server by themselves
  and fall back to the CLI; you change nothing, but if the server throttles ("Access token is invalid
  or expired" although the token is fine) the script waits and retries, which can take a minute or
  two. Do not delete or restart the server.
- Before a step that adds methods, follow "Choosing the next step": measure the candidate
  applications on their own first and commit the best `UP` one.
- After every step, before committing it, run all four checks from section 7 of the task file.
  When a step uses Recipe D (or Recipe OR on a switch expression), run the guard with `--dedup`; when it uses Recipe S, with
  `--together` over the original and the new files (both flags when both apply).
- Keep a step only on the verdict `UP`. On `WORSE`, `FLAT` or `DOWN`, or if any check fails,
  revert it. A step that adds a parameter named with `@` (such as `bool? @static`) is `WORSE`
  whatever the tool says, because CodeScene skips such methods.
- A new private method must not reuse a name that already exists anywhere in the class. If your
  file is one part of a partial class, search all of its parts first. Other agents may be working
  on other parts at the same time.
- When a test fails, write down the full name of the failing test before you do anything else.
  Then follow the procedure in AGENTS.md.
- Stop and report if anything is unclear. An unfinished task is fine.

## When to stop

Stop after at most 25 commits, or when no step scores `UP` any more, whichever comes first.

Before you report, run the end-of-task checks of *The verification loop*: `dotnet build Jellyfin.sln`
with no new warning, then `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build`, and give
the results. The full suite runs once per lane batch, not per task.

## What to report

Finish with the report block at the end of the task file, filled in. If you split the file, give
the score of the original and of each new file. For each smell still present when you stop, give
one line: whether you tried it and its verdict, or why no recipe applies. List the recipes you added
(with their codes) and the candidates you did not add separately, with the file and method where
each came up.
