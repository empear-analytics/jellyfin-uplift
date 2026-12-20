#!/usr/bin/env python3
"""Generate the per-file task files and the backlog of the refactoring campaign.

Reads the scope (docs/refactoring/scope.json) and a Code Health sweep of it
(docs/refactoring/scope-baseline.json, written by codehealth_sweep.py) and writes
docs/refactoring/tasks/Rnn-<File>.md for every scope file below 10.00, ranked worst
first, plus docs/refactoring/BACKLOG.md. Smells are mapped to the recipes of
PLAYBOOK.md by the recipes' "use when"; a smell no recipe covers is listed as such,
to be reported rather than fixed.

Usage:
    python tools/make_refactoring_tasks.py
"""

from __future__ import annotations

import argparse
import json
import re
import subprocess
from collections import defaultdict
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
DOCS = REPO / "docs" / "refactoring"

# The recipes whose "use when" names the smell (PLAYBOOK.md). Anything else has no recipe.
RECIPES = {
    "Bumpy Road Ahead": "E, ET, CI, CX, XL, XR, EH",
    "Deep, Nested Complexity": "G, CI, CX, XR, EH",
    "Complex Conditional": "P",
    "Complex Method": "G, E, P, ET, CI, SS, CX, XL, XR, OR",
    "Brain Method": "G, E, P",
    "Large Method": "E, ET, SS",
    "Code Duplication": "D",
    "Lines of Code in a Single File": "S (not first)",
    "Number of Functions in a Single Module": "S (not first)",
    "Overall Code Complexity": "follows the functions",
    "Excess Number of Function Arguments": "CX, PO (a non-private signature only as Recipe PO allows)",
    "Primitive Obsession": "PO",
    "String Heavy Function Arguments": "PO",
}

# Phase 2 (whole codebase): each project is a lane, with the unit-test project that covers it.
# The fast loop (PLAYBOOK.md, "The verification loop") runs these after every step; the
# integration tests run once at the end of a task, the full suite once per lane batch.
TESTS = {
    "MediaBrowser.Controller": ["Jellyfin.Controller.Tests"],
    "MediaBrowser.Model": ["Jellyfin.Model.Tests"],
    "MediaBrowser.Common": ["Jellyfin.Common.Tests"],
    "MediaBrowser.MediaEncoding": ["Jellyfin.MediaEncoding.Tests"],
    "MediaBrowser.Providers": ["Jellyfin.Providers.Tests"],
    "MediaBrowser.XbmcMetadata": ["Jellyfin.XbmcMetadata.Tests"],
    "Emby.Naming": ["Jellyfin.Naming.Tests"],
    "Emby.Server.Implementations": ["Jellyfin.Server.Implementations.Tests"],
    "Jellyfin.Server.Implementations": ["Jellyfin.Server.Implementations.Tests"],
    "Jellyfin.Api": ["Jellyfin.Api.Tests"],
    "Jellyfin.Server": ["Jellyfin.Server.Tests"],
    "src/Jellyfin.LiveTv": ["Jellyfin.LiveTv.Tests"],
    "src/Jellyfin.Networking": ["Jellyfin.Networking.Tests"],
    "src/Jellyfin.Extensions": ["Jellyfin.Extensions.Tests"],
    "src/Jellyfin.Drawing.Skia": ["Jellyfin.Drawing.Skia.Tests"],
    "src/Jellyfin.MediaEncoding.Hls": ["Jellyfin.MediaEncoding.Hls.Tests"],
    "src/Jellyfin.MediaEncoding.Keyframes": ["Jellyfin.MediaEncoding.Keyframes.Tests"],
}
INTEGRATION_TESTS = "Jellyfin.Server.Integration.Tests"

# The projects published as plugin packages (a <PackageId> in the .csproj). Their public and
# protected members are plugin API; Recipe PO's public-method exception never applies here.
PLUGIN_API = ("MediaBrowser.Controller/", "MediaBrowser.Model/", "MediaBrowser.Common/", "Emby.Naming/",
              "Jellyfin.Data/", "src/Jellyfin.Extensions/", "src/Jellyfin.MediaEncoding.Keyframes/",
              "src/Jellyfin.Database/Jellyfin.Database.Implementations/")

# Smells that only a signature change removes. With public and protected signatures frozen
# (owner, 2026-12-11), a file whose every remaining smell is one of these on a non-private
# member has reached its plateau: it gets no task, only a row in the backlog's plateau table.
SIGNATURE_SMELLS = {"Excess Number of Function Arguments", "Constructor Over-Injection",
                    "Primitive Obsession", "String Heavy Function Arguments"}
ACCESS = re.compile(r"\b(public|protected|internal)\b")


def project_of(rel: str) -> tuple[str, Path | None]:
    """The project folder of a file (the nearest folder above it holding a .csproj) and that .csproj."""
    folder = (REPO / rel).parent
    while folder != REPO:
        found = sorted(folder.glob("*.csproj"))
        if found:
            return folder.relative_to(REPO).as_posix(), found[0].relative_to(REPO)
        folder = folder.parent
    return Path(rel).parts[0], None


def lane_of(rel: str) -> str:
    """The lane: the project, with src/Jellyfin.Database/* as one lane."""
    project, _ = project_of(rel)
    return "src/Jellyfin.Database" if project.startswith("src/Jellyfin.Database/") else project


def frozen_member(rel: str, function: dict) -> bool:
    """Whether a flagged member's declaration is public, protected or internal (so PO cannot change it)."""
    line = function.get("start-line")
    if not line:
        return True
    lines = (REPO / rel).read_text(encoding="utf-8-sig", errors="replace").splitlines()
    declaration = " ".join(lines[line - 1:line + 1]) if line <= len(lines) else ""
    if not ACCESS.search(declaration):
        return False  # private, explicitly or by default
    outside_packages = not rel.startswith(PLUGIN_API)
    # Recipe PO's exception: a public method outside the plugin packages may take a parameter object.
    return not (outside_packages and "public" in declaration and "override" not in declaration)


def at_plateau(entry: dict) -> bool:
    """Every remaining smell needs a frozen signature changed: nothing in the playbook can move the file."""
    smells = entry["smells"]
    if not smells or any(s["category"] not in SIGNATURE_SMELLS for s in smells):
        return False
    for s in smells:
        if s["category"] == "Constructor Over-Injection":
            continue  # constructors are never changed (dependency injection)
        if not s["functions"]:
            return False  # file-level Primitive Obsession or String Heavy Function Arguments: PO groups may clear it
        if not all(frozen_member(entry["path"], f) for f in s["functions"]):
            return False
    return True

# Internal members that the existing tests call directly; see test-harness.md, "What the tests freeze".
FROZEN_INTERNALS = {
    "MediaBrowser.MediaEncoding/Probing/ProbeResultNormalizer.cs": ["GetEstimatedAudioBitrate"],
    "MediaBrowser.MediaEncoding/Probing/ProbeResultNormalizer.MediaStream.cs": ["GetFrameRate", "IsNearSquarePixelSar"],
    "MediaBrowser.Model/Dlna/StreamBuilder.cs": ["ContainerReasons"],
    "Jellyfin.Api/Controllers/DynamicHlsController.cs": ["GetDolbyVisionHevcCodecTag", "GetSegmentLengthsInternal", "WaitForActiveTranscodingRequests"],
    "Jellyfin.Api/Helpers/MediaInfoHelper.cs": ["GetPublishedLiveStreamPath"],
    "Jellyfin.Api/Helpers/RequestHelpers.cs": ["GetUserId"],
}

NUMBER = re.compile(r"(\d+)")

# Files whose tests kill under this share of mutants are barely protected; their task files
# say so (test-harness.md documents why these stay untested).
PROTECTION_FLOOR = 0.30


def mutation_scores() -> dict[str, dict[str, float]]:
    """Per file and profile, the share of mutants killed (mutation-after.json)."""
    data = json.loads((DOCS / "mutation-after.json").read_text(encoding="utf-8"))
    scores: dict[str, dict[str, float]] = defaultdict(dict)
    for part in data.values():
        for profile, result in part["profiles"].items():
            for rel, counts in result["files"].items():
                total = sum(counts.values())
                if total:
                    scores[rel.replace("\\", "/")][profile] = (counts.get("Killed", 0) + counts.get("Timeout", 0)) / total
    return scores


def number(details: str | None) -> int | None:
    m = NUMBER.search(details or "")
    return int(m.group(1)) if m else None


def code_lines(path: Path) -> int:
    lines = 0
    for line in path.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        s = line.strip()
        if s and not s.startswith("//") and s not in "{}":
            lines += 1
    return lines


def churn(rel: str) -> int:
    out = subprocess.run(["git", "log", "--oneline", "--follow", "--", rel], cwd=REPO, capture_output=True, text=True).stdout
    return len(out.splitlines())


def functions(smells: list[dict]) -> list[dict]:
    """One row per flagged method, with the numbers each smell reports."""
    rows: dict[str, dict] = defaultdict(lambda: {"smells": set(), "line": None})
    for smell in smells:
        for f in smell["functions"]:
            name = f["title"].split(":")[0]
            row = rows[name]
            row["name"] = name
            row["smells"].add(smell["category"])
            line = f.get("start-line")
            if line and (row["line"] is None or (smell["category"] != "Complex Conditional" and line < row["line"])):
                row["line"] = line
            value = number(f.get("details"))
            key = {
                "Complex Method": "cc",
                "Deep, Nested Complexity": "nesting",
                "Bumpy Road Ahead": "bumps",
                "Complex Conditional": "conditionals",
                "Excess Number of Function Arguments": "arguments",
            }.get(smell["category"])
            if key and value is not None:
                row[key] = row.get(key, 0) + value if key == "conditionals" else value
    covered = set(RECIPES)
    ordered = sorted(rows.values(), key=lambda r: (-len(r["smells"] & covered), -(r.get("cc") or 0), -(r.get("nesting") or 0), r["name"]))
    return ordered


def recipes_for(row: dict) -> list[str]:
    steps = []
    if "Deep, Nested Complexity" in row["smells"]:
        steps.append(f"**Recipe G (guard clauses)** - nesting is {row.get('nesting')}, target is under 4.")
    if "Bumpy Road Ahead" in row["smells"]:
        steps.append(f"**Recipe E (extract function)** - {row.get('bumps')} bumps; each bump is a missing method.")
    if "Complex Conditional" in row["smells"]:
        steps.append(f"**Recipe P (named predicate)** - {row.get('conditionals')} complex conditional expression(s).")
    if row["smells"] & {"Complex Method", "Brain Method"}:
        if steps:
            steps.append(f"**Then, while Complex Method remains** (cyclomatic complexity {row.get('cc')}): Recipes G, E, P as they apply, one recipe per commit.")
        else:
            steps.append(f"**Recipes G, E, P** - cyclomatic complexity {row.get('cc')}; reduce it with the recipes above as they apply.")
    if "Code Duplication" in row["smells"]:
        steps.append("**Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).")
    if "Excess Number of Function Arguments" in row["smells"]:
        detail = f" ({row['arguments']} arguments)" if row.get("arguments") else ""
        steps.append(f"*Excess Number of Function Arguments*{detail} - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.")
    for smell in sorted(row["smells"] - set(RECIPES)):
        detail = f" ({row['arguments']} arguments)" if smell == "Excess Number of Function Arguments" and row.get("arguments") else ""
        steps.append(f"*{smell}*{detail} - **no recipe in the playbook.** Leave it and report it.")
    return steps


def suitable(recipes: set[str]) -> str:
    if recipes & {"E", "D", "S", "ET", "CI", "SS", "CX", "XL", "PO", "XR", "EH"}:
        return "strongest available agent"
    if "G" in recipes:
        return "mid-capability agent or better"
    return "any agent"


def show(value) -> str:
    return "-" if value in (None, 0) else str(value)


def task_text(task_id: str, entry: dict) -> str:
    rel, score = entry["path"], entry["score"]
    stem = Path(rel).stem
    lane = lane_of(rel)
    _, csproj = project_of(rel)
    tests = TESTS.get(project_of(rel)[0], [])
    rows = entry["functions"]
    codes = (r.split(" (")[0] for s in entry["smells"] for r in RECIPES.get(s["category"], "").split(", "))
    recipes = sorted({c for c in codes if re.fullmatch(r"[A-Z]{1,3}", c)})
    uncovered = sorted({s["category"] for s in entry["smells"]} - set(RECIPES))

    out = [f"# {task_id} - refactor `{rel}`", ""]
    out += ["| Field | Value |", "| --- | --- |"]
    out += [f"| Baseline Code Health | **{score:.2f}** / 10 ({entry['band'].capitalize()}) |"]
    out += ["| Exit target | **10.00** |"]
    out += [f"| File size | {entry['lines']} lines ({entry['code_lines']} lines of code) |"]
    out += [f"| Git churn | {entry['churn']} commits |"]
    out += [f"| Lane | `{lane}` |"]
    out += [f"| Recipes needed | {', '.join(recipes) if recipes else 'none'} |"]
    out += [f"| Smells without a recipe | {', '.join(uncovered) if uncovered else 'none'} |"]
    out += [f"| Suitable for | {suitable(set(recipes))} |"]
    mutation = entry.get("mutation", {})
    shown = " / ".join(f"{100 * mutation[p]:.0f}%" if p in mutation else "-" for p in ("stryker", "mull"))
    out += [f"| Mutation score (Stryker / Mull) | {shown} |", ""]
    if mutation and min(mutation.values()) < PROTECTION_FLOOR:
        out += ["> [!WARNING]"]
        out += ["> **The tests barely protect this file** (mutation score below 30%, see"]
        out += ["> [`../test-harness.md`](../test-harness.md)). A behaviour change here would most likely pass"]
        out += ["> every check, so the recipes are the only protection: apply them exactly. Work the task"]
        out += ["> like any other, and say in the report that the changes are effectively unverified.", ""]

    out += ["## 1. Read these first", ""]
    out += ["- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply."]
    out += ["- [`../README.md`](../README.md) - campaign rules and the definition of done.", ""]

    out += ["## 2. Record the baseline before touching anything", ""]
    out += ["```bash", f"python tools/codehealth_check.py {rel}", "```", ""]
    out += [f"The score must read {score:.2f}. If it does not, this file changed after the task was"]
    out += ["written - stop and report that instead of proceeding.", ""]

    out += ["## 3. What CodeScene flags here", "", "| Smell | Severity (1-3) | Recipe |", "| --- | --- | --- |"]
    for s in sorted(entry["smells"], key=lambda s: -(s.get("indication") or 0)):
        out += [f"| {s['category']} | {s.get('indication')} | {RECIPES.get(s['category'], 'none - report it')} |"]
    out += [""]
    size_smells = [s["category"] for s in entry["smells"] if s["category"] in ("Lines of Code in a Single File", "Number of Functions in a Single Module")]
    if size_smells:
        out += [f"This file also trips **{' and '.join(size_smells)}**. Splitting it (Recipe S) is never the first step:"]
        out += ["work the steps below once, then split when they stall on the file's size, and keep going on the new files.", ""]
    out += ["If Recipe E or P steps score `DOWN` or `WORSE` only because they bring *Number of Functions in a Single"]
    out += ["Module*, that is the signal for Recipe S (see the playbook).", ""]

    out += ["## 4. What must not change here", ""]
    out += ["- **Public and protected signatures are frozen** (owner, 2026-12-11, as in the ImageMagick campaign):"]
    out += ["  do not change their names, parameters, return types or accessibility. New members you add are `private`."]
    if rel.startswith(PLUGIN_API):
        out += ["- This file is in a **plugin package**: Recipe PO's public-method exception does not apply here."]
    else:
        out += ["- Recipe PO's public-method exception may apply (see its conditions). Public members may be called"]
        out += ["  from the tests or other projects: the solution build at the end of the task tells you if you broke one."]
    if rel in FROZEN_INTERNALS:
        names = ", ".join(f"`{n}`" for n in FROZEN_INTERNALS[rel])
        out += [f"- The existing tests call these internal members directly: {names}. Keep each one, with"]
        out += ["  its name, signature and class. You may move its body into new private methods."]
    out += ["- Nothing in `tests/` may be modified.", ""]

    out += ["## 5. Target methods, highest leverage first", ""]
    out += ["| # | Method | Line | Cyclomatic | Nesting | Bumps | Complex conditionals |", "| --- | --- | --- | --- | --- | --- | --- |"]
    for i, r in enumerate(rows, 1):
        out += [f"| {i} | `{r['name']}` | {show(r['line'])} | {show(r.get('cc'))} | {show(r.get('nesting'))} | {show(r.get('bumps'))} | {show(r.get('conditionals'))} |"]
    out += ["", "Thresholds: cyclomatic complexity under 9, nesting depth under 4.", ""]

    out += ["## 6. Steps", ""]
    out += ["Work **one method at a time, in the order above**. After each method run the verification in"]
    out += ["section 7. Do not batch several methods into one change.", ""]
    for i, r in enumerate(rows, 1):
        out += [f"### Step {i}: `{r['name']}`" + (f" (line {r['line']})" if r["line"] else ""), ""]
        out += [f"- {step}" for step in recipes_for(r)]
        out += ["", f"Commit message: `refactor({stem}): simplify {r['name']}`", ""]
    file_level = [s["category"] for s in entry["smells"] if not s["functions"]]
    if file_level:
        out += ["### File-level smells", ""]
        for category in file_level:
            out += [f"- *{category}*: {RECIPES.get(category, 'no recipe in the playbook. Report it.')}"]
        out += [""]
    out += ["### Final step: re-measure, then stop", "", "Once the score reaches 10.00, **stop**.", ""]

    out += ["## 7. Verification - the fast loop: all four after EVERY step, before committing it", ""]
    out += ["The tools compare your working tree with `HEAD`, so run them before `git commit`. To"]
    out += ["re-check a commit you already made, add `--base HEAD~1`.", ""]
    build = csproj.as_posix() if csproj else "Jellyfin.sln"
    out += ["**1 - the project still builds, warnings included.**", "", "```bash", f"dotnet build {build}", "```", ""]
    out += ["Zero errors, and no new warning in the file you changed. If the step changed another file or a"]
    out += ["non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.", ""]
    out += ["**2 - the unit tests of this project still pass.**", "", "```bash"]
    if tests:
        out += [f"dotnet test tests/{t}" for t in tests]
    else:
        out += ["# this project has no unit-test project: the build and the guard are the only per-step checks"]
    out += ["```", ""]
    out += ["**3 - no constant was removed or altered.**", "", "```bash", f"python tools/refactor_guard.py {rel}", "```", ""]
    out += ["A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor."]
    out += ["Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add"]
    out += ["`--dedup`; for Recipe S add `--together` and list the original file and the new ones.", ""]
    out += ["**4 - the metric improved.**", "", "```bash", f"python tools/codehealth_check.py {rel}", "```", ""]
    out += ["- `UP`, build passed, tests passed, guard passed: commit and continue."]
    out += [f"- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- {rel}` and move to the next method."]
    out += ["- Tests or guard **failed**: revert that step, no exceptions.", ""]

    out += ["## 8. Definition of done", ""]
    out += ["- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report"]
    out += ["- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings"]
    out += [f"- [ ] `dotnet test tests/{INTEGRATION_TESTS} --no-build` passes (the full suite runs once per lane batch, not per task)"]
    dedup = "--dedup " if "D" in recipes else ""
    out += [f"- [ ] `python tools/refactor_guard.py --base <start commit> {dedup}--together {rel} <any files split off it>` reports no removed literals"]
    out += ["- [ ] Each commit covers one method and uses the message format above"]
    out += ["- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty", ""]

    out += ["## 9. Report back", "", "Reply with exactly this, filled in:", "", "```"]
    out += [f"Task: {task_id} ({rel})", f"Baseline score: {score:.2f}", "Final score:    <x.xx>"]
    out += [f"Steps completed: <n> of {len(rows)}", "Steps reverted:  <n>   (list which, and why)"]
    out += ["Smells left without a recipe: <list, or NONE>", "Build: PASS / FAIL", "Tests: PASS / FAIL"]
    if mutation and min(mutation.values()) < PROTECTION_FLOOR:
        out += ["Protection: LOW - the tests barely cover this file; the changes are effectively unverified"]
    out += ["Commits: <sha list>", "Unsure about: <free text, or NONE>", "```", ""]
    return "\n".join(out)


def existing_progress(backlog: Path) -> dict[str, tuple[str, str]]:
    """The Current and Status columns of the backlog's progress table, kept across regenerations."""
    if not backlog.is_file():
        return {}
    rows = {}
    in_progress = False
    for line in backlog.read_text(encoding="utf-8").splitlines():
        if line.startswith("## Progress"):
            in_progress = True
        elif in_progress and re.match(r"\| R[\d-]+ \|", line):
            cells = [c.strip() for c in line.strip("|").split("|")]
            rows[cells[0]] = (cells[2], cells[3])
    return rows


def main() -> None:
    ap = argparse.ArgumentParser(description="Generate the task files and backlog of one campaign round.")
    ap.add_argument("--round", type=int, default=1,
                    help="round 1 (default): tasks R01.. and BACKLOG.md; round N: tasks RN-01.. and BACKLOG-roundN.md")
    ap.add_argument("--sweep", help="codehealth_sweep.py output to plan from (default: scope-baseline.json)")
    args = ap.parse_args()
    sweep_path = Path(args.sweep) if args.sweep else DOCS / "scope-baseline.json"
    sweep = json.loads(sweep_path.read_text(encoding="utf-8"))
    prefix = "R" if args.round == 1 else f"R{args.round}-"
    backlog = DOCS / ("BACKLOG.md" if args.round == 1 else f"BACKLOG-round{args.round}.md")
    mutation = mutation_scores()
    entries = []
    for f in sweep["files"]:
        if f.get("score") is None or f["score"] >= 10:
            continue
        path = REPO / f["path"]
        entry = dict(f)
        entry["lines"] = len(path.read_text(encoding="utf-8-sig", errors="replace").splitlines())
        entry["code_lines"] = code_lines(path)
        entry["churn"] = churn(f["path"])
        entry["functions"] = functions(f["smells"])
        entry["mutation"] = mutation.get(f["path"], {})
        entries.append(entry)
    entries.sort(key=lambda e: (e["score"], -e["code_lines"]))
    plateau = [e for e in entries if at_plateau(e)]
    entries = [e for e in entries if not at_plateau(e)]
    width = 3 if len(entries) > 99 else 2

    tasks = DOCS / "tasks"
    tasks.mkdir(exist_ok=True)
    for old in tasks.glob(prefix + "*.md"):
        if re.match(re.escape(prefix) + r"\d{2,3}-", old.name):
            old.unlink()
    rows = []
    for i, entry in enumerate(entries, 1):
        task_id = f"{prefix}{i:0{width}d}"
        name = f"{task_id}-{Path(entry['path']).stem}.md"
        (tasks / name).write_text(task_text(task_id, entry), encoding="utf-8", newline="\n")
        worst = max(entry["functions"], key=lambda r: r.get("cc") or 0, default=None)
        worst_text = f"`{worst['name']}` (cc {worst['cc']})" if worst and worst.get("cc") else "-"
        rows.append((task_id, name, entry, worst_text))

    out = ["# Backlog" + ("" if args.round == 1 else f", round {args.round}"), ""]
    out += ["Every scope file below Code Health 10.00, ranked worst first. Generated by"]
    out += [f"`tools/make_refactoring_tasks.py` from `{sweep_path.name}` (sweep at "
            + sweep.get("commit", "?")[:10] + ").", ""]
    out += ["See [`README.md`](README.md) for the campaign rules and [`PLAYBOOK.md`](PLAYBOOK.md) for the"]
    out += ["allowed transformations.", ""]
    lanes: dict[str, list] = defaultdict(list)
    for row in rows:
        lanes[lane_of(row[2]["path"])].append(row)
    out += ["## Lanes", ""]
    out += ["One lane per project. Lanes share no files, so agents in different lanes can work at the"]
    out += ["same time, each in its own worktree. Within a lane, take the tasks worst first.", ""]
    out += ["| Lane | Tasks | Lines of code | Red | Yellow | Green | Unit tests |", "| --- | --- | --- | --- | --- | --- | --- |"]
    for lane, lrows in sorted(lanes.items(), key=lambda kv: -sum(r[2]["code_lines"] for r in kv[1])):
        es = [r[2] for r in lrows]
        tests = ", ".join(TESTS.get(project_of(es[0]["path"])[0], [])) or "none"
        out += [f"| `{lane}` | {len(es)} | {sum(e['code_lines'] for e in es):,} | {sum(e['score'] < 4 for e in es)} | "
                f"{sum(4 <= e['score'] < 9 for e in es)} | {sum(e['score'] >= 9 for e in es)} | {tests} |"]
    out += ["", "## Tasks", ""]
    out += ["| Task | Lane | File | Score | LoC | Churn | Mutation (S / M) | Recipes | Smells without a recipe | Worst method |"]
    out += ["| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |"]
    for task_id, name, e, worst in rows:
        recipes = sorted({r for s in e["smells"] for r in RECIPES.get(s["category"], "").replace(" (not first)", "").split(", ") if len(r) == 1})
        uncovered = sorted({s["category"] for s in e["smells"]} - set(RECIPES))
        m = e["mutation"]
        low = " (low)" if m and min(m.values()) < PROTECTION_FLOOR else ""
        mutation_text = " / ".join(f"{100 * m[p]:.0f}" if p in m else "-" for p in ("stryker", "mull")) + low
        out += [f"| [{task_id}](tasks/{name}) | `{lane_of(e['path'])}` | `{e['path']}` | **{e['score']:.2f}** | {e['code_lines']} | {e['churn']} | {mutation_text} | "
                f"{', '.join(recipes) or '-'} | {', '.join(uncovered) or '-'} | {worst} |"]
    total_loc = sum(e["code_lines"] for _, _, e, _ in rows)
    if plateau:
        out += ["", "## Plateau: no task", ""]
        out += ["Every smell left in these files needs a public or protected signature changed (or is"]
        out += ["Constructor Over-Injection), and those signatures are frozen. They count as done.", ""]
        out += ["| File | Score | Smells |", "| --- | --- | --- |"]
        for e in plateau:
            out += [f"| `{e['path']}` | {e['score']:.2f} | {', '.join(sorted({s['category'] for s in e['smells']}))} |"]
    out += ["", "## Aggregate", ""]
    out += [f"- **{len(rows)} files** below 10.00 with a task, {total_loc:,} lines of code; {len(plateau)} more at the frozen-signature plateau"]
    out += [f"- {sum(len(e['functions']) for _, _, e, _ in rows)} flagged methods"]
    optimal = sum(1 for f in sweep["files"] if f.get("score") is not None and f["score"] >= 10)
    unscored = sum(1 for f in sweep["files"] if f.get("score") is None)
    out += [f"- The other {optimal} scored scope files are already at 10.00; {unscored} scope files have no methods to score", ""]
    out += ["## Progress", "", "Update as tasks land.", "", "| Task | Baseline | Current | Status |", "| --- | --- | --- | --- |"]
    progress = existing_progress(backlog)
    for task_id, _, e, _ in rows:
        current, status = progress.get(task_id, ("-", "not started"))
        out += [f"| {task_id} | {e['score']:.2f} | {current} | {status} |"]
    backlog.write_text("\n".join(out) + "\n", encoding="utf-8", newline="\n")
    print(f"wrote {len(rows)} task files and {backlog.name}")


if __name__ == "__main__":
    main()
