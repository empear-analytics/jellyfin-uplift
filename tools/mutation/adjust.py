#!/usr/bin/env python3
"""Adjusted mutation score per source file, after the ImageMagick gate (tools/oracle/gate.py).

Plain    = (killed + timeout) / (killed + timeout + survived + no coverage)   (Stryker's score)
Adjusted = the same, with the survivors that cannot be observed left out: mutants the tool
           names itself (statements that only write a log line, text of exception messages)
           and mutants a person has read and judged equivalent or unreachable
           (verdicts file, keyed by file, mutator, line text and replacement so that it survives
           edits elsewhere in the file).  Survivors nobody has judged stay in the denominator.

Per file the newest report that scored that file is used (mutation/narrow/*/reports and
mutation/*/reports).  Usage:
  adjust.py [--root DIR] [--verdicts FILE] [--out FILE] [--dump DIR]
--dump writes one survivor list per file (line | mutator | replacement | source line | auto class)
for reading by hand.
"""
import argparse
import glob
import json
import os
import re
import sys
from collections import Counter

LOG_RE = re.compile(r"\b(?:_?logger|Logger|_log|log)\s*\??\.\s*(?:Log\w*|Write\w*)\s*\(|\bLog(?:Trace|Debug|Information|Warning|Error|Critical)\s*\(")
THROW_RE = re.compile(r"\bthrow\s+new\s+\w+\s*\(|\bnew\s+\w*Exception\s*\(")
GUARD_RE = re.compile(r"ArgumentNullException\.ThrowIfNull|ArgumentException\.ThrowIf|ArgumentOutOfRangeException\.ThrowIf|ObjectDisposedException\.ThrowIf")


def statement_text(src_lines, line, col):
    """Text of the statement that holds the mutated position: from the previous ';', '{' or '}' line end."""
    start = line - 1
    while start > 0 and start > line - 12:
        prev = src_lines[start - 1].rstrip()
        if prev.endswith((";", "{", "}")) or prev.strip().startswith(("#", "//")):
            break
        start -= 1
    return "\n".join(src_lines[start:line])


def auto_class(m, src_lines):
    """Name a survivor that no observation can distinguish; '' when it must be judged."""
    loc = m["location"]["start"]
    line = loc["line"]
    stmt = statement_text(src_lines, line, loc["column"])
    mut = m["mutatorName"]
    if LOG_RE.search(stmt):
        return "log-only"
    if mut == "String mutation" and THROW_RE.search(stmt):
        return "message-only"
    if mut == "String mutation" and GUARD_RE.search(stmt):
        return "message-only"
    return ""


def key_of(rel, m, src_lines):
    loc = m["location"]["start"]
    text = src_lines[loc["line"] - 1].strip() if 0 < loc["line"] <= len(src_lines) else ""
    return "|".join((rel, m["mutatorName"], text, str(m.get("replacement", "")), str(loc["column"] - (len(src_lines[loc["line"] - 1]) - len(src_lines[loc["line"] - 1].lstrip())) if 0 < loc["line"] <= len(src_lines) else 0)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__ + "/.."))))
    ap.add_argument("--reports", default="")
    ap.add_argument("--verdicts", default="")
    ap.add_argument("--out", default="")
    ap.add_argument("--dump", default="")
    ap.add_argument("--union", action="store_true", help="a mutant killed in any report of the file counts as killed")
    ap.add_argument("--discount", default="", help="comma-separated suite names; a kill only by tests of these suites does not count (static-state inflation) unless its key is in --confirmed")
    ap.add_argument("--confirmed", default="", help="json list of mutant keys confirmed as real kills")
    ap.add_argument("--trust", default="", help="comma-separated batch id prefixes whose reports ran with the fixed suites: their kills always count")
    a = ap.parse_args()
    trust = [x for x in a.trust.split(",") if x]
    six = set(x for x in a.discount.split(",") if x)
    confirmed = set(json.load(open(a.confirmed, encoding="utf-8"))) if a.confirmed and os.path.exists(a.confirmed) else set()
    import re as _re
    reports = glob.glob(os.path.join(a.reports, "narrow", "*", "reports", "mutation-report.json")) + \
        glob.glob(os.path.join(a.reports, "*", "reports", "mutation-report.json"))
    reports.sort(key=os.path.getmtime)
    best = {}  # relative file -> (mtime, report path, data)
    ever_killed = {}  # relative file -> keys of mutants killed in any report (union of runs)
    for rp in reports:
        try:
            d = json.load(open(rp, encoding="utf-8"))
        except Exception:
            continue
        mt = os.path.getmtime(rp)
        tn = {}
        for _f, _v in d.get("testFiles", {}).items():
            for _t in _v.get("tests", []):
                tn[_t["id"]] = _t["name"]
        for path, v in d["files"].items():
            c = Counter(m["status"] for m in v["mutants"])
            if c["Killed"] + c["Timeout"] + c["Survived"] + c["NoCoverage"] == 0:
                continue
            rel = path.replace("\\", "/")
            for marker in ("/jellyfin/jellyfin/", "/jellyfin/wt-rec/"):
                if marker in rel:
                    rel = rel.split(marker, 1)[1]
                    break
            if not any(os.path.basename(os.path.dirname(os.path.dirname(rp))).startswith(t) for t in trust) or rel not in best:
                best[rel] = (mt, rp, v)
            if a.union or six:
                s_lines = v["source"].split("\n")
                ek = ever_killed.setdefault(rel, set())
                for m in v["mutants"]:
                    if m["status"] in ("Killed", "Timeout"):
                        k_ = key_of(rel, m, s_lines)
                        trusted = any(os.path.basename(os.path.dirname(os.path.dirname(rp))).startswith(t) for t in trust)
                        if six and k_ not in confirmed and not trusted:
                            kb = m.get("killedBy") or []
                            suites_ = {(_re.search(r"(\w+?)AcceptanceTests", tn.get(t, "")) or [None, "?"])[1] for t in kb}
                            if kb and suites_ <= six:
                                continue  # only static-state suites killed it: not counted
                        ek.add(k_)
    verdicts = {}
    if a.verdicts and os.path.exists(a.verdicts):
        verdicts = json.load(open(a.verdicts, encoding="utf-8"))
    rows = []
    for rel, (mt, rp, v) in sorted(best.items()):
        src = v["source"].split("\n")
        c = Counter()
        auto = Counter()
        judged = Counter()
        left = []
        for m in v["mutants"]:
            st = m["status"]
            if a.union and st in ("Survived", "NoCoverage") and key_of(rel, m, src) in ever_killed.get(rel, ()):
                st = "Killed"
            elif six and st in ("Killed", "Timeout") and key_of(rel, m, src) not in ever_killed.get(rel, ()):
                st = "Survived"
            if st in ("Killed", "Timeout"):
                c["killed"] += 1
            elif st in ("Survived", "NoCoverage"):
                c["surv" if st == "Survived" else "nocov"] += 1
                cls = auto_class(m, src)
                kd = verdicts.get(key_of(rel, m, src))
                if cls:
                    auto[cls] += 1
                elif kd:
                    judged[kd["kind"]] += 1
                else:
                    left.append((m["location"]["start"]["line"], m["mutatorName"], m.get("replacement", ""), src[m["location"]["start"]["line"] - 1].strip(), st, key_of(rel, m, src)))
        total = c["killed"] + c["surv"] + c["nocov"]
        if total == 0:
            continue
        excused = sum(auto.values()) + sum(judged.values())
        plain = 100.0 * c["killed"] / total
        adj = 100.0 * c["killed"] / max(1, total - excused)
        rows.append((rel, total, c["killed"], c["surv"], c["nocov"], plain, sum(auto.values()), sum(judged.values()), adj, len(left), os.path.basename(os.path.dirname(os.path.dirname(rp)))))
        if a.dump and left:
            os.makedirs(a.dump, exist_ok=True)
            with open(os.path.join(a.dump, rel.replace("/", "__") + ".txt"), "w", encoding="utf-8") as f:
                f.write("# %s  total %d killed %d  open %d\n" % (rel, total, c["killed"], len(left)))
                keys = []
                for n, (ln, mu, rep, text, st, key) in enumerate(sorted(left)):
                    keys.append(key)
                    f.write("%d | %d | %s | %s | %s | %s\n" % (n, ln, st[0], mu, str(rep)[:60].replace("\n", " "), text[:140]))
            json.dump(keys, open(os.path.join(a.dump, rel.replace("/", "__") + ".keys.json"), "w", encoding="utf-8"))
    out = ["| File | Mutants | Killed | Surv | NoCov | Plain | Auto-excused | Judged | Adjusted | Open | Run |", "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |"]
    for r in sorted(rows, key=lambda r: r[8]):
        out.append("| %s | %d | %d | %d | %d | %.1f%% | %d | %d | %.1f%% | %d | %s |" % r)
    text = "\n".join(out)
    if a.out:
        open(a.out, "w", encoding="utf-8").write(text + "\n")
    print(text)
    tk = sum(r[2] for r in rows)
    tt = sum(r[1] for r in rows)
    te = sum(r[6] + r[7] for r in rows)
    print("\n%d files, %d mutants, plain %.1f%%, adjusted %.1f%%" % (len(rows), tt, 100.0 * tk / tt, 100.0 * tk / (tt - te)))


if __name__ == "__main__":
    main()
