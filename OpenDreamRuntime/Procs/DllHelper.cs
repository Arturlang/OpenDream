using System.IO;
using System.Runtime.InteropServices;
using OpenDreamRuntime.Resources;

namespace OpenDreamRuntime.Procs;

public static class DllHelper {
    private static readonly Dictionary<string, nint> LoadedDlls = new();
    private static readonly Dictionary<(nint DLL, string ExportName), nint> LoadedExports = new();

    public static unsafe delegate* unmanaged[Cdecl]<int, byte**, byte*> ResolveDllTarget(
        DreamResourceManager resource,
        string dllName,
        string funcName) {
        // stdcall convention
        if (funcName.Contains('@'))
            throw new NotSupportedException("Stdcall calling convention is not supported in OpenDream");

        var dll = GetDll(resource, dllName);

        if (!LoadedExports.TryGetValue((dll, funcName), out var export)) {
            if (!NativeLibrary.TryGetExport(dll, funcName, out export))
                throw new MissingMethodException($"FFI: Unable to find symbol {funcName} in library {dllName}");

            LoadedExports.Add((dll, funcName), export);
        }

        return (delegate* unmanaged[Cdecl]<int, byte**, byte*>)export;
    }

    private static nint GetDll(DreamResourceManager resource, string dllName) {
        if (LoadedDlls.TryGetValue(dllName, out var dll))
            return dll;

        dll = ResolveDll(resource, dllName);
        LoadedDlls.Add(dllName, dll);
        return dll;
    }

    private static nint ResolveDll(DreamResourceManager resource, string dllName) {
        Exception? directLoadException = null;
        try {
            return NativeLibrary.Load(dllName);
        } catch (Exception e) when (e is DllNotFoundException or BadImageFormatException) {
            directLoadException = e;
        }

        // Simple load didn't pass, try next to dmb.
        var root = resource.RootPath;
        var fullPath = Path.Combine(root, dllName);
        if (!File.Exists(fullPath)) {
            if (directLoadException is BadImageFormatException)
                throw WrongBitness(dllName, FindFile(root, dllName), directLoadException);

            throw new DllNotFoundException($"FFI: Unable to load {dllName}. Looked up as \"{dllName}\" (the system's search: the game folder, then PATH) and at {fullPath}: not found. Loader error: {directLoadException.Message}", directLoadException);
        }

        try {
            return NativeLibrary.Load(fullPath);
        } catch (BadImageFormatException e) {
            throw WrongBitness(dllName, fullPath, e);
        } catch (DllNotFoundException e) {
            throw new DllNotFoundException($"FFI: Unable to load {dllName} at {fullPath}. Loader error: {e.Message}", e);
        }
    }

    /// <summary>The file the system's search found for a name: in the game folder, with .dll / .so added</summary>
    private static string? FindFile(string root, string dllName) {
        foreach (var dir in new[] { root, Directory.GetCurrentDirectory() }) {
            foreach (var name in new[] { dllName, dllName + ".dll", dllName + ".so", "lib" + dllName + ".so" }) {
                var path = Path.Combine(dir, name);
                if (File.Exists(path))
                    return Path.GetFullPath(path);
            }
        }

        return null;
    }

    // A 32-bit library (BYOND is 32-bit) in the 64-bit OpenDream server
    private static DllNotFoundException WrongBitness(string dllName, string? path, Exception e) {
        var stem = Path.GetFileNameWithoutExtension(dllName);
        var ext = Path.GetExtension(dllName);
        return new DllNotFoundException(
            $"FFI: {dllName} is a 32-bit library{(path != null ? $" ({path})" : "")}: OpenDream is 64-bit and needs a 64-bit build of it, such as {stem}64{ext}. Loader error: {e.Message}", e);
    }
}
