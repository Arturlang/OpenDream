# Performance and memory comparison

Short runs that compare OpenDream with BYOND. Each engine runs alone (never both at once), on the parity
harness ports, and `procs.stop()` kills only the processes this harness started.

    python -I perf.py micro                        # about 70 s for both engines
    python -I perf.py micro --only view,step       # cases whose name contains a part
    python -I perf.py micro --save before          # out/perf/micro_before.json
    python -I perf.py micro --baseline before      # adds an "OD vs base" column
    python -I perf.py micro --repeat 2             # each timed case twice, the faster kept (JIT warm)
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
- For a before/after of a small change, copy the old build (bin/Content.Server, bin/DMCompiler, Resources,
  RobustToolbox/Resources) to a folder, then run `micro --repeat 2` with `OD_ROOT=<folder>` and without, in
  turns, a few times each. Keep the fastest result of each case.
- "OD MB" and "OD grow" on timed cases are private memory. .NET keeps freed heap, so they show a peak,
  not what a case holds.

## locdiff

    python -I locdiff/locdiff.py --ref     # on the old code: save OD's result
    python -I locdiff/locdiff.py           # after a change: OD's result must be the same, line for line

A behaviour guard for speed work on movement. `locdiff/case.dm` does 400 seeded loc changes (turfs on two
z-levels, null, containers, Move(), step(), x set, delete while inside, on and off a turf in one proc, hooks
that move things) and logs loc, x/y/z, contents in order and locate()/range()/view() after each. The
reference is OD's own old result, not BYOND's: BYOND gives Crossed()/Uncrossed() in ref id order and OD does
not, so the two runs part soon. A change that is meant to change the result needs a new `--ref` (the contents
order change of 2026-12-04 did: objs before mobs, and contents of a container in nullspace).

## refdiff (newdeldiff, icondiff)

    python -I refdiff.py newdeldiff icondiff --ref    # on the old code (or OD_ROOT=<old build copy>): save OD's result
    python -I refdiff.py newdeldiff icondiff          # after a change: the same lines

More guards of the locdiff kind, one folder with a `case.dm` each (`parity/fixtures/test.dmi` is copied in):
- `newdeldiff`: seeded creates and deletes of objs and mobs (on turfs, in containers, nested, null loc, deleted in
  New(), deleted while a proc holds a reference, made in another atom's Del()); New/Del hooks in order, loc and
  contents of each live atom, turf contents, counts in world.
- `icondiff`: seeded Blend() of icons and colours (each blend mode, alpha, offsets, many states and dirs), GetPixel()
  of a grid in each state and dir, the same after image(), and which generated icons are the same resource.

## tgmc

Compiles TGMC when an input changed (OD: the json's fingerprint, ../fingerprint.py; BYOND: a source newer than
the dmb) (`--compile yes|no` to force),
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

## load

    python -I perf.py load [--client] --with byond[_client]     # OD only, about 2 minutes; BYOND's saved run beside it
    python -I perf.py load [--client] --engines byond --save byond[_client]   # record BYOND again (only when load.dm or TGMC changes)

A busy TGMC round with no players: `load.dm` (the director) is compiled into the tour's TGMC worktree
(`odtourload.dme`, ship multiz_debug), the round starts alone, and at one place on the ship it runs: 60 dressed
marines made, 40 AI runners that fight them for 10 s, 10 s of rifle fire (10 projectiles a tick), 10 explosions with
fire, then everything deleted. `--client` connects one client that watches the place as an observer, so the
server also sends the fight to a player.

Read the report with care:
- "load" is CPU seconds of the server process for each second of game time; "slow" is real / game time. OD's CPU
  is the sum of all its threads (the garbage collector too), BYOND's is one thread.
- Trust the long, busy phases (xeno_fight, gunfire) and spawn_marines. The short or light ones (idle, cleanup,
  explosions) change 2-4x from run to run.
- The "gc" lines are OD's GC change over each phase (`__od_gc_stats()`): MiB allocated is stable from run to run;
  collection counts are small (server GC, large gen0 budget) and the pause ms depend on where a collection falls.
  `--alloc xeno_fight,gunfire` adds a gc-verbose capture of each (read with `alloctop`; it slows the server).
- "cpu%max" is the highest world.cpu of the phase. On both engines world.cpu is the mean of the last 16 ticks
  (BYOND, recorded), so one long tick of N% shows as about N/16 for 16 ticks. The first tick of a phase also holds
  the one-shot work before it (spawn_xenos lands in xeno_fight's first tick, the qdel of all mobs in cleanup's).
- Long ticks: env `ROBUST_SLOW_TICK_MS=60` logs each longer tick in `load_od.log` with its parts (engine systems,
  content = DM, game state, flush) and the GC pause in it; `OPENDREAM_SLOW_PROC_MS=30` logs slow proc resumes with
  their stack and GC pause (one entry each 2 s). On OD `load.dm` also writes its PHASE lines to the server log.
- `--threads a,b`: exact CPU of each server thread (OS thread times) over 8 s of each phase. Use it, not the
  sampled profile, for thread shares: the sampler (dotnet-sampled-thread-time) counts waits and spins as CPU and
  shows the DM interpreter loop as an unnamed `?!?` frame under `DMProcState.Resume` (its GC poll), with
  `PollGCWorker` under it.
- `--procs a,b` (use `--engines byond,od` once, then OD alone): DM proc self time of each phase on both engines,
  side by side, most OD excess first (`perf.py procs a,b` prints it again). It slows both engines: not a reference run.
- A run is slow (about 40 s boot, 45 s of phases, 15-45 s compile when a source changed): run it for a change that
  should move these numbers, not as a routine test. `--save before` / `--baseline before` compares two OD runs.

First results (2026-12-02, Tools build, other work on the machine): fight 1.6x BYOND's CPU, gunfire 1.3x (1.7x with
a client), 60 marines made in 6.8 s of CPU against 2.1 s (3.3x). One watching client adds about a third to OD's load.
