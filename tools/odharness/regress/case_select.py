"""Case selection for client.py: --cat, --cats, --changed (categories.py holds the tables)."""
import ast, fnmatch, inspect, re, subprocess
from pathlib import Path

import categories

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
MAIN_BRANCH = "implimentations-master-merge"
_src = {}


def target(fn):
    """The case's own function: a case registered as a lambda calls <module>.run_<x>"""
    if fn.__name__ != "<lambda>":
        return fn
    g, names = fn.__globals__, fn.__code__.co_names
    for i, n in enumerate(names):
        if n.endswith("_cases") and n in g:
            for m in names[i + 1:]:
                if callable(getattr(g[n], m, None)):
                    return getattr(g[n], m)
    return fn


def source(cases, name):
    if name not in _src:
        t = target(cases[name])
        try:
            _src[name] = (Path(inspect.getsourcefile(t)).name, t.__name__, inspect.getsource(t))
        except (OSError, TypeError):
            _src[name] = ("", "", "")
    return _src[name]


def cats_of(name):
    return set(categories.CASE_CATS.get(name, "").split())


def check(cases):
    """Faults of the tables (no game started): cases with no or an unknown category, unknown categories in the path
    table, path entries that match no file, smoke cases that are not cases"""
    faults = []
    known = set(categories.CATEGORIES) | {"none", "full"}
    for c in cases:
        if not cats_of(c):
            faults.append(f"case {c} has no category (categories.CASE_CATS)")
        for k in cats_of(c) - set(categories.CATEGORIES):
            faults.append(f"case {c}: unknown category {k}")
    for c in categories.CASE_CATS:
        if c not in cases:
            faults.append(f"categories.CASE_CATS has {c}, which is not a case")
    if not by_cat(cases, {"smoke"}):
        faults.append("no case in the smoke category")
    files = tracked_files()
    for pat, cats in categories.PATH_CATS:
        for k in set(cats.split()) - known:
            faults.append(f"path entry {pat}: unknown category {k}")
        if not any(fnmatch.fnmatchcase(f, pat) for f in files):
            faults.append(f"path entry {pat} matches no file in the repository")
    return faults


def tracked_files():
    # A submodule is listed as its folder
    r = subprocess.run(["git", "-C", str(REPO), "ls-files"], capture_output=True, text=True, encoding="utf-8")
    return r.stdout.split()


def by_cat(cases, wanted):
    return [c for c in cases if cats_of(c) & wanted]


def default_base():
    def git(*a):
        return subprocess.run(["git", "-C", str(REPO), *a], capture_output=True, text=True).stdout.strip()
    head = git("rev-parse", "HEAD")
    base = git("merge-base", "HEAD", MAIN_BRANCH)
    if base and base != head:
        return base
    # On the main branch (or a branch with no commit yet): the uncommitted work, else the last commit
    return "HEAD" if git("status", "--porcelain", "--untracked-files=no") else "HEAD~1"


def _git(*a):
    return subprocess.run(["git", "-C", str(REPO), *a], capture_output=True, text=True, encoding="utf-8").stdout


def _sides(base):
    """BASE (to the working tree) or OLD..NEW (two commits) as git diff arguments"""
    return base.split("..", 1) if ".." in base else [base]


def changed_paths(base):
    """Paths changed from base to the working tree and new files not yet tracked, or between the two commits of a
    range OLD..NEW"""
    paths = set(_git("diff", "--name-only", *_sides(base)).split())
    if ".." not in base:
        paths |= set(_git("ls-files", "--others", "--exclude-standard").split())
    return sorted(p for p in paths if not p.startswith("local/"))


def file_text(base, path):
    if ".." in base:
        return _git("show", f"{_sides(base)[1]}:{path}")
    return (REPO / path).read_text("utf-8")


def changed_lines(base, path):
    """Line numbers in the new file that changed (a deletion counts at its place)"""
    out = _git("diff", "-U0", *_sides(base), "--", path)
    lines = set()
    for m in re.finditer(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", out, re.M):
        start, count = int(m[1]), int(m[2]) if m[2] is not None else 1
        lines.update(range(start, start + max(count, 1)))
    return lines


def functions_at(base, path, lines):
    """(names of the top-level functions holding the lines, other line numbers)"""
    try:
        tree = ast.parse(file_text(base, path))
    except (OSError, SyntaxError):
        return set(), set(lines)
    spans = [(n.lineno, n.end_lineno, n.name) for n in tree.body if isinstance(n, (ast.FunctionDef, ast.ClassDef))]
    names, rest = set(), set()
    for ln in lines:
        hit = [name for a, b, name in spans if a <= ln <= b]
        if hit:
            names.update(hit)
        else:
            rest.add(ln)
    return names, rest


def cases_of_functions(cases, file, funcs):
    """Cases of that file whose own function is in funcs, or whose code calls one of them (a helper)"""
    out = set()
    for c in cases:
        f, fname, src = source(cases, c)
        if f != file:
            continue
        if fname in funcs or any(re.search(rf"\b{re.escape(fn)}\(", src) for fn in funcs):
            out.add(c)
    return out


def cases_named_in(base, path, lines, cases):
    """Cases a changed table line names (CASES entries, TIMED, SHARD_GROUPS)"""
    text = file_text(base, path).split("\n")
    names = set()
    for ln in lines:
        if 0 < ln <= len(text):
            names |= {w for w in re.findall(r'"(\w+)"', text[ln - 1]) if w in cases}
    return names


def cases_of_scene(cases, scene):
    return {c for c in cases if c == scene or f'"{scene}"' in source(cases, c)[2]}


def by_change(cases, base):
    """(cases, lines of the report, whether the full suite is needed)"""
    picked, report, full = set(), [], False
    paths = changed_paths(base)
    report.append(f"changed from {base}: {len(paths)} paths")
    for p in paths:
        m = re.match(r"tools/odharness/scenes/([^/]+)/", p)
        if m:
            got = cases_of_scene(cases, m[1])
            if got:
                picked |= got
                report.append(f"  {p}: scene {m[1]} -> cases {' '.join(sorted(got))}")
            else:
                full = True
                report.append(f"  {p}: scene {m[1]} is used by no client case found -> smoke; NO MAPPING")
            continue
        m = re.match(r"tools/odharness/regress/(client|\w+_cases)\.py$", p)
        if m:
            file = f"{m[1]}.py"
            funcs, rest = functions_at(base, p, changed_lines(base, p))
            got = cases_of_functions(cases, file, funcs) | cases_named_in(base, p, rest, cases)
            if rest and file != "client.py":
                got |= {c for c in cases if source(cases, c)[0] == file}
            # A function no case calls in client.py is the runner (main, odh, the reuse plumbing): all cases
            loose = sorted(f for f in funcs if not cases_of_functions(cases, file, {f}))
            if file == "client.py" and loose:
                full = True
            picked |= got
            note = f" (top-level lines {sorted(rest)[:8]}: tables, imports)" if rest else ""
            if file == "client.py" and loose:
                note += f"; runner functions {' '.join(loose)}: full suite"
            report.append(f"  {p}: functions {' '.join(sorted(funcs)) or '-'}{note} -> cases "
                          f"{' '.join(sorted(got)) or '-'}")
            continue
        hit = next(((pat, cats) for pat, cats in categories.PATH_CATS if fnmatch.fnmatchcase(p, pat)), None)
        if hit is None:
            full = True
            report.append(f"  {p}: NO MAPPING (add it to categories.PATH_CATS) -> smoke")
            continue
        pat, cats = hit
        wanted = set(cats.split())
        if "full" in wanted:
            full = True
        got = set(by_cat(cases, wanted - {"none", "full"}))
        picked |= got
        report.append(f"  {p}: {pat} -> {cats} ({len(got)} cases)")
    return picked, report, full


def describe(cases, times, default_secs):
    rows = []
    for k, text in categories.CATEGORIES.items():
        members = by_cat(cases, {k})
        secs = sum(times.get(c, default_secs) for c in members)
        rows.append(f"{k:10} {len(members):4} cases  ~{secs / 60:5.1f} min  {text}")
    return rows
