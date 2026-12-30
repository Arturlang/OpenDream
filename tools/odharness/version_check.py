"""Checks a build's version (MSBuild/OpenDream.Version.proj) for a tagged commit, a commit after a tag, local changes, no
tag, a source archive, a VERSION file and no git. Uses a small repository in out/version_check, never this one. Takes 15 s.
python -I version_check.py      (prints PASS or FAIL, exit code 0 or 1)"""
import json
import os
import shutil
import stat
import subprocess
import sys
import tarfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
OD = HERE.parents[1]
OUT = HERE / "out" / "version_check"
REPO = OUT / "repo"
fails = []


def run(*args, cwd=REPO):
    return subprocess.run(args, cwd=cwd, capture_output=True, text=True, check=True).stdout.strip()


def git(*args):
    return run("git", "-c", "user.name=t", "-c", "user.email=t@example.org", "-c", "commit.gpgsign=false",
               "-c", "tag.gpgsign=false", "-c", "core.autocrlf=false", *args)


def expect(what, version, commit, file_version, root=REPO, env=None):
    r = subprocess.run([shutil.which("dotnet"), "msbuild", str(root / "MSBuild/OpenDream.Version.proj"), "-nologo",
                        "-t:GetOpenDreamVersion", "-getItem:OpenDreamVersion"], capture_output=True, text=True,
                       env={**(env or os.environ), "MSBUILDDISABLENODEREUSE": "1"})
    try:
        item = json.loads(r.stdout)["Items"]["OpenDreamVersion"][0]
        got = item["Identity"], item["Commit"], item["FileVersion"]
    except (ValueError, KeyError, IndexError):
        got = r.stdout + r.stderr
    ok = got == (version, commit, file_version) and r.returncode == 0
    print(f"  {'ok  ' if ok else 'FAIL'} {what}: {got}")
    if not ok:
        fails.append(what)


def writable(function, path, _):
    os.chmod(path, stat.S_IWRITE)
    function(path)


if OUT.exists():
    shutil.rmtree(OUT, onerror=writable)
(REPO / "MSBuild").mkdir(parents=True)
shutil.copy(OD / "MSBuild/OpenDream.Version.proj", REPO / "MSBuild")
for name in ("VERSION", ".gitattributes"):
    shutil.copy(OD / name, REPO)
expect("no git, no version", "unknown", "unknown", "0.0.0.0")

git("init", "-q")
git("add", ".")
git("commit", "-q", "-m", "one")
one = git("rev-parse", "--short=8", "HEAD")
git("tag", "not-a-version")
expect("no tag", "unknown", one, "0.0.0.0")
git("tag", "-a", "v0.13.0", "-m", "x")
expect("tagged", "0.13.0", one, "0.13.0.0")
with open(REPO / "MSBuild/OpenDream.Version.proj", "a") as f:
    f.write("\n")
expect("tagged, with changes", "0.13.0+dirty", one + "+", "0.13.0.0")
git("commit", "-q", "-a", "-m", "two")
two = git("rev-parse", "--short=8", "HEAD")
expect("after the tag", f"0.13.0+1.g{two}", two, "0.13.0.1")

for ref, version, commit, file_version in (("v0.13.0", "0.13.0", one, "0.13.0.0"),
                                           ("HEAD", f"0.13.0+1.g{two}", two, "0.13.0.1")):
    git("archive", "-o", str(OUT / "source.tar"), ref)
    folder = OUT / f"source-{ref}"
    with tarfile.open(OUT / "source.tar") as t:
        t.extractall(folder, filter="data")
    expect(f"source archive of {ref}", version, commit, file_version, root=folder)

(folder / "VERSION").write_text("v0.14.0\n")
expect("VERSION written by hand", "0.14.0", "unknown", "0.14.0.0", root=folder)
(folder / "VERSION").write_text("1234567890123456789012345678901234567890")
expect("VERSION with only a commit", "unknown", "12345678", "0.0.0.0", root=folder)

no_git = os.pathsep.join(p for p in os.environ["PATH"].split(os.pathsep) if p and not shutil.which("git", path=p))
expect("git is not on the PATH", "unknown", "unknown", "0.0.0.0", env={**os.environ, "PATH": no_git})

shutil.rmtree(OUT, onerror=writable)
print("FAIL version_check: " + ", ".join(fails) if fails else "PASS version_check")
sys.exit(1 if fails else 0)
