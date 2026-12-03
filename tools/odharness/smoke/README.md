# TGMC smoke test

TGMC's own unit tests plus `tests.dm` (our checks for bugs that broke TGMC on OD), run headless on both
engines. Results are compared test by test, with runtimes and test notices.

    python -I smoke.py                 # fast mode, about 75 s on OD when nothing needs compiling
    python -I smoke.py --full          # also create_and_destroy and spawn_humans (minutes)
    python -I smoke.py --byond         # run BYOND again instead of the cached result
    python -I smoke.py --od-only       # never compile or run BYOND; compare with byond.json as it is
    python -I smoke.py --save-baseline # current OD result becomes the baseline for "new" lines

`smoke.py` writes `odsmoke.dme` and `odsmoke_tests.dm` next to `tgmc.dme` (excluded from the game's git status in
`.git/info/exclude`), compiles them when TGMC, `tests.dm` or the OD compiler changed, and runs with world
params `log-directory=odsmoke_<engine>` and `odsmoke_fast=1`. It uses the parity ports, so a TGMC started with
`odh.py` keeps running. Output: `out/smoke/od.json`, `byond.json`, `server_<engine>.log`.

## Add a check

Write a `/datum/unit_test/od_<name>` in `tests.dm`. Use `OD_ASSERT`/`OD_EQUAL` (TGMC undefines its own assert
macros after its test module). For a value whose right answer is "what BYOND does", log it with
`TEST_NOTICE(src, "...")`: notices are compared with the BYOND run. Comment what broke and why.

## BYOND side, hot reload

To work on a check against a running BYOND world without rebooting it, use auxtools (built from
`E:\GithubRepos\auxtools`, `target\i686-pc-windows-msvc\release\auxtools.exe`):

    auxtools launch odsmoke.dmb --detach --server dd -D UNIT_TESTS
    auxtools eval "..."        # run DM in the world
    auxtools log --runtimes    # runtimes with stacks
