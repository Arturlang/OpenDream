"""Is a compiled json up to date? (PERF-13 proposal 2)

A fingerprint file beside the json (<x>.json.fp) records what made it: the compiler (content hash of its built
files and DMStandard), the compile arguments (defines and flags), and each file the compile reads (the .dme and
its #include tree: .dm, .dmm, .dmf), each with size, mtime and content hash. The json is up to date when all of
these are the same now, and the json is the one written then (size and mtime).

A file with the same size and mtime is not read again. A file with a new mtime (git checkout, touch) is read
and hashed: same content, no compile. No timestamps are compared between files, so a rebuild of the compiler
that gives the same files, or a build of other projects, makes no json stale. A json with no fingerprint, or
one from another compiler build, is stale (the server refuses a json of another compiler: LOG-3).

The #include tree is read from the files themselves (every #include "x" line, also in #if blocks and block
comments: more files than the compiler reads is safe). Not inputs: resource files (.dmi, .ogg) that the code
names; the json holds only their paths. A resource file added for a path that the last compile could not
find needs a compile by hand (odh.py play --recompile, or delete the json)."""
import hashlib, json, os, re, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
OD = Path(os.environ.get("OD_ROOT", HERE.parents[1]))
COMPILER = OD / "bin" / "DMCompiler"
# Files of the compiler build that can change its output (the pdb can not)
COMPILER_FILES = ("DMCompiler.dll", "DMCompiler.exe", "DMCompiler.runtimeconfig.json", "DMCompiler.deps.json",
                  "Robust.Shared.Maths.dll")
VERSION = 1
INCLUDE = re.compile(rb'^[ \t]*#[ \t]*include[ \t]+"([^"\r\n]+)"', re.M)
SCAN_INCLUDES = (".dm", ".dme")


def blob_hash(b):
    return hashlib.blake2b(b, digest_size=16).hexdigest()


def read_hash(path):
    with open(path, "rb") as f:
        return blob_hash(f.read())


_compiler_memo = {}


def compiler_id(comp=None):
    """Content hash of the compiler build: its assemblies and DMStandard. Same files, same id (a rebuild that
    wrote the same bytes, or a touch, keeps the id). Memo by size + mtime for one process."""
    comp = Path(comp or COMPILER)
    files = [comp / n for n in COMPILER_FILES]
    std = comp / "DMStandard"
    files += sorted(p for p in std.rglob("*") if p.is_file())
    h = hashlib.blake2b(digest_size=16)
    for p in files:
        try:
            st = p.stat()
        except FileNotFoundError:
            h.update(f"{p.relative_to(comp).as_posix()}:missing\n".encode())
            continue
        key = (str(p), st.st_size, st.st_mtime_ns)
        if key not in _compiler_memo:
            _compiler_memo[key] = read_hash(p)
        h.update(f"{p.relative_to(comp).as_posix()}:{_compiler_memo[key]}\n".encode())
    return h.hexdigest()


def fp_path(js):
    js = Path(js)
    return js.with_name(js.name + ".fp")


def _stat(dirs, p):
    """(size, mtime_ns) of file p, or None. One directory listing for each folder (os.scandir): on Windows it gives
    size and mtime of all files of the folder in one call, where os.stat opens each file (TGMC: 2,666 files,
    os.stat 1-2 s on a busy PC)."""
    d, name = os.path.split(p)
    key = os.path.normcase(d)
    if key not in dirs:
        listing = {}
        try:
            with os.scandir(d) as it:
                for e in it:
                    try:
                        if e.is_file():
                            st = e.stat()
                            listing[os.path.normcase(e.name)] = (st.st_size, st.st_mtime_ns)
                    except OSError:
                        pass
        except OSError:
            pass
        dirs[key] = listing
    return dirs[key].get(os.path.normcase(name))


def scan(dme, old=None):
    """{rel path: [size, mtime_ns, hash, includes]} of dme and its #include tree, missing: [rel path], and the
    count of files read. old: the files of the last fingerprint; a file with the same size and mtime takes its
    hash and includes from there and is not read."""
    dme = Path(dme)
    root = str(dme.parent)
    old = old or {}
    files, missing, read = {}, [], 0
    todo = [os.path.normpath(str(dme))]
    seen = set()
    dirs = {}
    while todo:
        p = todo.pop()
        rel = os.path.normcase(os.path.relpath(p, root)).replace("\\", "/")
        if rel in seen:
            continue
        seen.add(rel)
        st = _stat(dirs, p)
        if st is None:
            missing.append(rel)
            continue
        prev = old.get(rel)
        if prev and prev[0] == st[0] and prev[1] == st[1]:
            h, inc = prev[2], prev[3]
        else:
            with open(p, "rb") as f:
                b = f.read()
            read += 1
            h = blob_hash(b)
            inc = []
            if p.lower().endswith(SCAN_INCLUDES):
                inc = [m.decode("utf-8", "replace").replace("\\", "/") for m in INCLUDE.findall(b)]
        files[rel] = [st[0], st[1], h, inc]
        base = os.path.dirname(p)
        todo.extend(os.path.normpath(os.path.join(base, i)) for i in reversed(inc))
    return files, sorted(missing), read


def load(js):
    try:
        fp = json.loads(fp_path(js).read_text("utf-8"))
    except (OSError, ValueError):
        return None
    return fp if isinstance(fp, dict) and fp.get("v") == VERSION else None


def _json_stat(js):
    try:
        st = os.stat(js)
    except OSError:
        return None
    return [st.st_size, st.st_mtime_ns]


def _write(js, fp):
    from probe import write_state  # atomic, retries while another process reads the file
    write_state(fp_path(js), fp, indent=None)


def check(js, dme, args):
    """(fresh, why, record). fresh: js is up to date for dme compiled with args (the compiler's arguments but the
    exe: flags, defines, the dme name). why: the first reason it is not, or "". record(): call after a compile
    that wrote js; a file changed after this check (during the compile) makes the json stale again."""
    js, dme = Path(js), Path(dme)
    start = time.time_ns()
    fp = load(js)
    comp = compiler_id()
    args = [str(x) for x in args]
    old = fp and fp.get("files")
    box = {}

    def record():
        """Inputs after the compile; files are read again only where changed since the check. A file written
        since the check is kept with no hash and mtime -1: the next check reads it and finds it changed."""
        files, missing, _ = scan(dme, box.get("files", old))
        for f in files.values():
            if f[1] >= start:
                f[1], f[2] = -1, ""
        _write(js, {"v": VERSION, "compiler": comp, "args": args, "files": files, "missing": missing,
                    "json": _json_stat(js)})

    why = ""
    if fp is None:  # no scan: a first compile does not read every file twice (tg cold: 85 s more)
        return False, "no fingerprint" if js.exists() else "no json", record
    if fp.get("json") != _json_stat(js):
        why = "json written by something else"
    elif fp["compiler"] != comp:
        why = "compiler changed"
    elif fp["args"] != args:
        why = f"arguments changed ({' '.join(fp['args'])} -> {' '.join(args)})"
    if why:
        return False, why, record
    files, missing, read = scan(dme, old)
    box["files"] = files
    new = {"v": VERSION, "compiler": comp, "args": args, "files": files, "missing": missing}
    if fp["missing"] != missing:
        why = "an included file was added or removed"
    else:
        old = fp["files"]
        changed = [r for r in files if r not in old or old[r][2] != files[r][2]]
        changed += [r for r in old if r not in files]
        if changed:
            why = f"{len(changed)} input files changed ({changed[0]})"
    if not why and read:
        # same content, new mtimes (checkout, touch): keep the new mtimes so the next check reads nothing
        _write(js, {**new, "json": fp["json"]})
    return not why, why, record
