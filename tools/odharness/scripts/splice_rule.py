"""Prints BYOND's splicetext results next to the normalised Start/End, to derive its error rule."""
import ast, re, sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
P = Path(__file__).resolve().parent.parent / "parity"
golden = dict(l.split("\t", 1) for l in (P / "golden" / "byond-516.1686" / "text.txt").read_text(encoding="utf-8").split("\n") if "\t" in l)
rows = set()
for line in (P / "build" / "text__quick" / "manifest.tsv").read_text(encoding="utf-8").split("\n"):
    parts = line.split("\t")
    if len(parts) < 3 or parts[1] != sys.argv[1]:
        continue
    m = re.fullmatch(rf'{parts[1]}\("([a-zA-Z ,]*)"(.*)\)', parts[2])
    if not m:
        continue
    args = [a.strip() for a in m.group(2).split(",")[1:]] if m.group(2) else []
    try:
        nums = [None if a == "null" else float(ast.literal_eval(a)) for a in args[:2]]
    except Exception:
        continue
    text, n = m.group(1), len(m.group(1))
    start = nums[0] if len(nums) > 0 else 1
    end = nums[1] if len(nums) > 1 else 0
    res = golden.get(parts[0], "?")
    rows.add((n, start, end, len(args), "ERR" if res.startswith("ERR") else res[:30]))
for r in sorted(rows, key=lambda r: (r[3], r[1] if r[1] is not None else -999, r[2] if r[2] is not None else -999)):
    print(r)
