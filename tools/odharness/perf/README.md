# Performance and memory comparison

Short runs that compare OpenDream with BYOND. Each engine runs alone (never both at once), on the parity
harness ports, and `procs.stop()` kills only the processes this harness started.

    python -I perf.py micro                        # about 70 s for both engines
    python -I perf.py micro --only view,step       # cases whose name contains a part
    python -I perf.py micro --save before          # out/perf/micro_before.json
    python -I perf.py micro --baseline before      # adds an "OD vs base" column
    python -I perf.py tgmc [--idle 20] [--dump]    # TGMC compile, boot and idle; a few minutes
    python -I perf.py heap <dir>                   # boot a small OD project, dump it, CLR type totals

Reports go to `../out/perf/micro.txt` and `../out/perf/tgmc.txt`. The latest results are also kept as
`../out/perf/<kind>_latest.json`.

## micro

`micro/cases.dm` has two kinds of case:

- `PERF(name, body)`: runs `body` for `--budget` seconds (0.3 default) and prints microseconds per run.
  Time comes from `world.tick_usage`, which counts from the start of the tick on both engines, so it has
  sub-millisecond resolution. The case does not sleep, so the tick does not change while it runs.
- `PERF_MEM(name, count, expr)`: keeps `count` results of `expr` (which can use `__i`) and prints the
  bytes for each. On OD the world calls `__od_gc_heap()` before and after: a full collection, then the
  managed heap size, so the result is exact and the same on each run. On BYOND, which frees memory at
  once, perf.py takes the median private memory before and while the objects are held (`--settle` ticks
  each). `_slots` measures the holding list alone; its cost comes off the other cases.

The world writes each step to `progress_<engine>.txt`. perf.py reads it on the sampler thread (every
50 ms), so each memory sample is kept with the case it was taken in. "OD MB" is the peak during the case
and "OD grow" the change from its first to its last sample.

Read the numbers with care:
- Timings change between runs (up to 2x on cases under 0.2 us, more when other programs use the CPU).
  Look at large ratios, or run twice.
- "OD MB" and "OD grow" on timed cases are private memory. .NET keeps freed heap, so they show a peak,
  not what a case holds.

## tgmc

Compiles TGMC when the source or the OD compiler is newer than the build (`--compile yes|no` to force),
with the compiler's peak memory. Then boots each engine with `log-directory=odperf_<engine>`, waits for
"Initializations complete" in the server output or `data/logs/odperf_<engine>/runtime.log`, and idles for
`--idle` seconds. It records boot time, memory at init, peak memory, CPU to init and idle CPU.

## Finding where OD memory goes

1. `perf.py micro`: the "held objects" table gives the cost of each kind of object on both engines. A
   large ratio there points at the runtime type to make smaller (for example `DreamObjectMovable`).
2. `perf.py tgmc --dump`: after the idle window, takes a process dump of the OD server. It writes
   `tgmc_od_clr.txt` (live CLR types by size: SOS `dumpheap -stat -live`) and runs `DMHeapAudit`
   (`tgmc_od_heap.txt`, see `DMHeapAudit/README.md`), which charges the heap to DM types and their vars.
   Read the CLR file first: DMHeapAudit covers DM objects only, and in TGMC most of the heap is other
   things (type definitions, list storage, turfs).
   `perf.py heap <dir>` does the same CLR count for a small project that writes `HELD READY` to world.log
   (`--wait TEXT` to change it), to find what one kind of object costs.
3. For memory that grows while the game runs (not held objects), `odh.py trace od-server` with a
   gc-verbose profile and `alloctop/` rank allocations by type and stack.

BYOND has no heap tools, so the comparison on its side is totals and the per-object costs from micro.
