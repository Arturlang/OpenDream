# Regression worlds

One small world per bug found in a real game (TGMC, tgstation, ...). Each one runs headless on OpenDream
and its output is compared with the BYOND result, so a fix that breaks again shows up at once.

    python -I regress.py                  # all cases on OD, compare with golden/
    python -I regress.py atom_exit_override
    python -I regress.py <case> --golden  # run BYOND first and save its result as golden/<case>.txt

Run it after a change to DMStandard or the runtime, next to the parity suites. A full run takes a few
seconds per case.

## Add a case

1. Make `cases/<name>/case.dm`. Write `/proc/regress_run()` and call `regress_log(name, value)` for each
   value to check. `lib.dm` gives a 10x10x1 map and writes `#DONE` after `regress_run()` returns.
2. Put the game code that caused the bug in the case (a global override is fine: each case is its own
   world). Start the file with a comment: what broke, in which game, and why.
3. Run with `--golden` to save the BYOND result, then without it to check OD.
4. Make sure the case fails without the fix (for DMStandard, copy the old file into
   `bin/DMCompiler/DMStandard` and run again; rebuild the compiler to put the new file back).

## Cases

| Case | Bug |
|---|---|
| `atom_exit_override` | Game overrides `/atom/Enter()`/`/atom/Exit()` without `..()`. DMStandard had turf rules in `/turf/Exit()`, below the game override, so `Uncross()` of contents still ran and TGMC moves failed (WASD, throw). |

Output and server logs are in `out/regress/<case>/`.
