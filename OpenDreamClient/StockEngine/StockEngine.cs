// Launcher build only (OdStockEngine, see Directory.Build.props): this folder is compiled instead of our engine fork's
// members. Each file stands in for one engine feature with the same names, as extension members and look-alike types,
// so the code that uses them is the same in both builds. The stand-ins do nothing, or what the official engine does.
// In the normal build this folder is not compiled and the fork's real members are used.
// The launcher build may not touch an engine member the official release lacks: its loader rejects the dll.

global using OpenDreamClient.StockEngine;
