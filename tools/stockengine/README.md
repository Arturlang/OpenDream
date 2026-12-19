# Launcher build (client on the official engine)

The stock SS14 launcher runs only official, signed engine builds and loads the client content the server serves. The
launcher build compiles `OpenDreamClient` and `OpenDreamShared` against the official RobustToolbox release named by
`OdStockEngineVersion` in `Directory.Build.props`, and leaves out what needs our engine fork. The normal build is not
changed by it.

```
python -I tools/stockengine/stock.py fetch    # official engine into RobustToolbox.Stock (git-ignored), once per version
python -I tools/stockengine/stock.py build    # launcher build into bin/Content.Client.Stock
python -I tools/stockengine/stock.py check    # engine load check over both builds (gate check "sandbox")
```

By hand: `dotnet build OpenDreamClient/OpenDreamClient.csproj -c Release -p:FullRelease=True -p:OdStockEngine=true`
(`-p:OdRobustDir=<dir>\` for another official engine checkout; `OD_STOCK_ROBUST` does the same for stock.py).

## How the code is split

- `OdStockEngine=true` defines `OD_STOCK_ENGINE`, points the engine imports at `OdRobustDir`, and builds into
  `obj.stock/` and `bin/Content.Client.Stock`, `bin/Content.Shared.Stock`.
- `OpenDreamClient/StockEngine/` is compiled only in the launcher build. It stands in for fork engine members with the
  same names (C# 14 extension members and look-alike types), so the code that calls them is the same in both builds.
  Each stand-in does nothing or what the official engine does.
- `*.Fork.cs` files are compiled only in the normal build (fork-only cvars, find in page, the `LoopStats` alias).
  Partial methods call into them; with the file left out, the call is gone.
- The test probe, prompt test hook and perf overlay are left out of the launcher build; `StockEngine/TestHooks.cs`
  keeps the counters the rest of the client writes.
- `Resources/**/X.stock.ext` is the launcher build's copy of `X.ext` where the official engine cannot load ours (two
  shaders with fork-only `blend_mode` keywords). Packaging for the launcher puts it in place of `X.ext`; other
  packages leave it out.

## The check

`stock.py check` runs `tools/SandboxCheck` (the engine's own `AssemblyTypeChecker`: type whitelist and ILVerify, as a
sandboxed client runs it at load):

- the normal build against our engine: sandbox faults such as collection expressions or u8 literals;
- the launcher build against the official engine: also any engine member the official release lacks.

One `ERROR` line per fault, exit 1 on any. With no `RobustToolbox.Stock` the launcher half is skipped.

## Stay check (an official client against our server)

`stock.py stay [--seconds N] [--no-build] [--server-cvar k=v]...` (default 60 s; ports by `ODH_SLOT`):

- builds the launcher build, packages it and puts it where a FULL_RELEASE client started by hand mounts it
  (`<official engine>/bin/Client/Resources`); `--no-build` uses what is there;
- compiles `stayworld/` (64x64, two objs a turf so the join's full state is cut by the entity budget; the player walks
  each tick; every 22 s a big enter on level 2, level 2 made again under the player, back to level 1);
- starts this tree's server (our engine fork, `net.pvs_churn_log=5`) and the official `Robust.Client.exe` headless
  (`--launcher --self-contained`, the official WebView module);
- passes when, at the end, the client still runs, its log has no read or apply error ("Failed to deserialize",
  "invalid ID", "Caught exception", disconnect, sandbox violation), it applied a full state, the server's churn lines
  show new state acks from it in every 5 s window, a big enter and z change finished, and it was not logged out.
Logs in `bin/stay/`. With no official engine it prints `SKIP stay`. A server that sends a state layout the official
client cannot read fails it within seconds ("Failed to deserialize packet.", logged out, no acks).
