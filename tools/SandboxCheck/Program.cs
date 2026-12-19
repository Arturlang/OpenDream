using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

// Usage: SandboxCheck --engine <dir with Robust.Shared.dll> [--module <dir>]... <content dll>...
// Runs the engine's AssemblyTypeChecker like ModLoader does on a sandboxed client.
// The checker stops after ILVerify errors, so the type check runs as a second pass.
// Exit code: 0 all pass, 1 errors, 2 usage or setup fault.

string? engineDir = null;
var moduleDirs = new List<string>();
var dlls = new List<string>();
for (var i = 0; i < args.Length; i++) {
    if (args[i] == "--engine" && i + 1 < args.Length) {
        engineDir = Path.GetFullPath(args[++i]);
    } else if (args[i] == "--module" && i + 1 < args.Length) {
        moduleDirs.Add(Path.GetFullPath(args[++i]));
    } else {
        dlls.Add(Path.GetFullPath(args[i]));
    }
}

if (engineDir == null || dlls.Count == 0) {
    Console.Error.WriteLine("usage: SandboxCheck --engine <dir> [--module <dir>]... <content dll>...");
    return 2;
}

var sharedPath = Path.Combine(engineDir, "Robust.Shared.dll");
if (!File.Exists(sharedPath)) {
    Console.Error.WriteLine($"no Robust.Shared.dll in {engineDir}");
    return 2;
}

var alc = new EngineLoadContext(engineDir);
var shared = alc.LoadFromAssemblyPath(sharedPath);
var checkerType = shared.GetType("Robust.Shared.ContentPack.AssemblyTypeChecker", true)!;
var sawmillType = shared.GetType("Robust.Shared.Log.ISawmill", true)!;

var modules = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
foreach (var dll in dlls) {
    var bytes = File.ReadAllBytes(dll);
    using var pe = new PEReader(new MemoryStream(bytes));
    var md = pe.GetMetadataReader();
    modules[md.GetString(md.GetAssemblyDefinition().Name)] = bytes;
}

var failed = false;
var total = 0;
foreach (var dll in dlls) {
    var name = Path.GetFileNameWithoutExtension(dll);
    var lines = new List<string>();
    lines.AddRange(RunPass(verifyIL: true, typeCheck: false, dll));
    lines.AddRange(RunPass(verifyIL: false, typeCheck: true, dll));
    var pdb = PdbLines.TryOpen(dll);
    foreach (var line in lines.Distinct()) {
        var where = pdb?.Locate(line);
        Console.WriteLine(where == null ? $"ERROR {line}" : $"ERROR {line}  @ {where}");
    }

    total += lines.Count;
    if (lines.Count > 0)
        failed = true;
    Console.WriteLine($"{name}: {(lines.Count == 0 ? "PASS" : $"FAIL ({lines.Count} errors)")}");
}

Console.WriteLine(failed ? $"SANDBOX CHECK FAILED: {total} errors" : "SANDBOX CHECK PASSED");
return failed ? 1 : 0;

List<string> RunPass(bool verifyIL, bool typeCheck, string dll) {
    var proxy = DispatchProxy.Create(sawmillType, typeof(CollectingSawmill));
    var collector = (CollectingSawmill) proxy;
    var checker = Activator.CreateInstance(checkerType,
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { proxy }, null)!;
    checkerType.GetProperty("VerifyIL")!.SetValue(checker, verifyIL);
    checkerType.GetProperty("DisableTypeCheck")!.SetValue(checker, !typeCheck);
    checkerType.GetField("EngineModuleDirectories")!.SetValue(checker, moduleDirs.ToArray());

    var createResolver = checkerType.GetMethod("CreateResolver", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var resolver = (IDisposable) createResolver.Invoke(checker, new object?[] { modules })!;
    var check = checkerType.GetMethods(BindingFlags.Instance | BindingFlags.Public)
        .Single(m => m.Name == "CheckAssembly" && m.GetParameters().Length == 2);
    using var stream = File.OpenRead(dll);
    bool ok;
    try {
        ok = (bool) check.Invoke(checker, new object[] { stream, resolver })!;
    } finally {
        resolver.Dispose();
    }

    var errors = collector.Errors.ToList();
    if (!ok && errors.Count == 0)
        errors.Add($"{Path.GetFileNameWithoutExtension(dll)}: check failed with no message");
    // Summary lines repeat what the detailed lines already say.
    errors.RemoveAll(e => e.Contains("failed type checks") || e.StartsWith("Hint:") ||
                          e.Contains("Failed to verify IL"));
    return errors;
}

public class CollectingSawmill : DispatchProxy {
    public readonly ConcurrentQueue<string> Errors = new();

    protected override object? Invoke(MethodInfo? method, object?[]? args) {
        if (method == null)
            return null;
        if (method.ReturnType == typeof(bool))
            return true;
        if (method.ReturnType != typeof(void))
            return null;

        var level = method.Name;
        var msgIndex = 0;
        if (method.Name == "Log" && args is { Length: > 0 }) {
            level = args[0]?.ToString() ?? "";
            msgIndex = args.Length > 1 && args[1] is Exception ? 2 : 1;
        }

        if (level is not ("Error" or "Fatal" or "Warning"))
            return null;
        if (args == null || args.Length <= msgIndex || args[msgIndex] is not string msg)
            return null;

        Errors.Enqueue(msg);
        return null;
    }
}

sealed class EngineLoadContext(string dir) : AssemblyLoadContext("engine") {
    protected override Assembly? Load(AssemblyName name) {
        var path = Path.Combine(dir, name.Name + ".dll");
        return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
    }
}

// Maps "method: <ret> <Type>.<Name>(...)" plus "Offset IL_xxxx" in a verifier line to a source line.
sealed class PdbLines {
    private static readonly Regex MethodRx = new(@"method: \S+ (?<type>[^\s(]+)\.(?<name>[^.(\s]+)\(", RegexOptions.Compiled);
    private static readonly Regex OffsetRx = new(@"Offset IL_(?<off>[0-9A-Fa-f]{4})", RegexOptions.Compiled);

    private readonly Dictionary<string, List<(int Offset, string Where)>> _points = new();

    public static PdbLines? TryOpen(string dll) {
        var pdbPath = Path.ChangeExtension(dll, ".pdb");
        if (!File.Exists(pdbPath))
            return null;
        try {
            return new PdbLines(dll, pdbPath);
        } catch (BadImageFormatException) {
            return null;
        }
    }

    private PdbLines(string dll, string pdbPath) {
        using var pe = new PEReader(File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(pdbPath));
        var pdb = provider.GetMetadataReader();
        foreach (var handle in md.MethodDefinitions) {
            var def = md.GetMethodDefinition(handle);
            var type = md.GetTypeDefinition(def.GetDeclaringType());
            var key = $"{md.GetString(type.Name)}.{md.GetString(def.Name)}";
            var debug = pdb.GetMethodDebugInformation(handle.ToDebugInformationHandle());
            foreach (var sp in debug.GetSequencePoints()) {
                if (sp.IsHidden)
                    continue;
                var doc = pdb.GetString(pdb.GetDocument(sp.Document).Name);
                if (!_points.TryGetValue(key, out var list))
                    _points[key] = list = new();
                list.Add((sp.Offset, $"{Shorten(doc)}:{sp.StartLine}"));
            }
        }
    }

    private static string Shorten(string doc) {
        doc = doc.Replace('\\', '/');
        foreach (var root in new[] { "/OpenDreamClient/", "/OpenDreamShared/" }) {
            var i = doc.LastIndexOf(root, StringComparison.Ordinal);
            if (i >= 0)
                return doc[(i + 1)..];
        }

        return doc;
    }

    public string? Locate(string line) {
        var m = MethodRx.Match(line);
        if (!m.Success)
            return null;
        var typeName = m.Groups["type"].Value;
        var cut = typeName.LastIndexOfAny(new[] { '.', '/', '+' });
        var key = $"{typeName[(cut + 1)..]}.{m.Groups["name"].Value}";
        if (!_points.TryGetValue(key, out var list) || list.Count == 0)
            return null;
        var o = OffsetRx.Match(line);
        if (!o.Success)
            return list[0].Where;
        var offset = Convert.ToInt32(o.Groups["off"].Value, 16);
        var best = list[0];
        foreach (var p in list) {
            if (p.Offset <= offset && p.Offset >= best.Offset)
                best = p;
        }

        return best.Where;
    }
}
