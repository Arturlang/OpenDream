# Byondapi shim with the BYOND 516.1674 functions (TG-26, 2026-12-10)

OpenDream's byondcore.dll / libbyond.so (the "shim") comes from the NuGet package OpenDreamByondApi, built from
github.com/OpenDreamProject/OpenDreamByondApi (MIT, Rust cdylib with a C++ error handler). Version 1.0.0 follows
byondapi.h 516.1651. Libraries built on 516.1674 (tg's navmap_pathfinder through the meowtonin crate) load every
function of that header and fail when one is missing.

The 516.1674 functions (`ByondValue_Equiv`, `ByondValue_IsType`, `Byond_CreateListLen`,
`Byond_CreateDimensionalList`, `Byond_ListRemove`, `Byond_Return`, `Byond_SetLastError`, and `Byond_LastError(buf,
buflen)` in place of the old `Byond_LastError()`) are in:
- `OpenDreamByondApi-516.1674.patch`: the shim change (git am on OpenDreamByondApi 947b3f3). Its new trampolines
  come after the old ones, so the C# side also works with an old shim (the Linux one, see below). The patch also
  writes out the byondapi.h types: bindgen needed libclang, which is not on this PC.
- `OpenDreamRuntime/ByondApi/ByondApi.Functions516.cs` and the Trampolines struct: the C# side. ByondValue_IncRef /
  DecRef keep Byondapi's own count of each object, as BYOND does: a library can take back only the references it
  was given (meowtonin gives back each value it drops).
- `nuget-local/opendreambyondapi.1.0.1-od.2.nupkg` (repo root, package source "local" in nuget.config): win-x64
  from the patched shim; linux-x64 is still 1.0.0's libbyond.so (no Rust toolchain in WSL here), so on Linux the
  new functions are absent and 516.1674 libraries still do not load.

Make the package again: apply the patch to a clone, `cargo build --release` in it, then
`python -I pack.py <clone> <version> [--linux <libbyond.so>]` and set the version in Directory.Packages.props.
Give rustc a `--remap-path-prefix` for the home folder and for the clone (`.cargo/config.toml`, `[build] rustflags`),
or the library holds local paths.

Test: `python -I run.py [--byond]` (ODH_SLOT): builds `testlib` (meowtonin 0.3.5, a proc for each new function) and
runs `test516.dm` on OpenDream through odtest.py, and with --byond the 32-bit build on BYOND 516 through byondtest.py
(both pass; with the 1.0.0 shim OpenDream fails: the library does not load).
