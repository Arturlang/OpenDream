using System.IO;
using System.Linq;
using System.Text;
using JetBrains.Annotations;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Resources;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// A savefile: a tree of directories, each with a stream of values and subdirectories (see <see cref="SaveNode"/>).
/// savefile["path"] &lt;&lt; value replaces a directory's value; savefile &lt;&lt; value writes at the stream position of
/// the current directory (cd), and savefile &gt;&gt; var reads there. eof is set when the position is at the end.
/// An object is stored in a ".N" subdirectory of the directory holding it: its type, then what its Write() writes
/// (by default, the vars that differ from their initial values). OpenDream keeps savefiles on disk as ExportText(),
/// after a header line. Each savefile datum has its own copy of the file's contents, as in BYOND.
/// </summary>
public sealed partial class DreamObjectSavefile : DreamObject {
    public override bool ShouldCallNew => false;

    /// <summary>
    /// Cache list for all savefiles, used to keep track for datums using it
    /// </summary>
    public static readonly List<DreamObjectSavefile> Savefiles = new();

    /// <summary>
    /// Real savefile location on the host OS
    /// </summary>
    public DreamResource? Resource;

    /// <summary>
    /// Savefiles that have been modified since the last flush, processed at the end of the tick
    /// </summary>
    private static readonly HashSet<DreamObjectSavefile> SavefilesToFlush = new();

    private static ISawmill? _sawmill;

    /// <summary>
    /// Temporary savefiles should be deleted when the DreamObjectSavefile is deleted. Temporary savefiles can be created by creating a new savefile datum with a null filename or an entry in the world's resource cache
    /// </summary>
    private bool _isTemporary;

    private SaveNode _root = new();

    /// <summary>The path of a BYOND-format file that was read and is not yet backed up</summary>
    private string? _byondOriginal;

    /// <summary>The BYOND file had values that read as null</summary>
    private bool _byondLossy;
    private string _currentPath = "/";

    /// <summary>The file is not a savefile: writes give "savefile is read-only", and it is not flushed</summary>
    private bool _readOnly;

    /// <summary>The stream position in the current directory's values</summary>
    private int _position;

    /// <summary>Whether the last stream operation was a write. A read after writes starts at the beginning.</summary>
    private bool _wroteLast;

    /// <summary>The name var, once set</summary>
    private DreamValue? _name;

    /// <summary>The objects stored so far by the current write, by their directory path, so a second reference points to the first</summary>
    private Dictionary<DreamObject, string>? _writtenObjects;

    /// <summary>The objects made so far by the current read, by their directory path</summary>
    private Dictionary<string, DreamObject>? _readObjects;

    /// <summary>Lists, files and appearances already stored by the current write, so repeats become references</summary>
    private Dictionary<object, (string Path, SaveValue Saved)>? _written;

    /// <summary>Lists created by the current read. Holds a ref to each.</summary>
    private Dictionary<SaveValue, DreamList>? _readLists;

    /// <summary>The dir list. It is the same list each time, and it is deleted with the savefile.</summary>
    private SavefileDirList? _dirList;

    public SaveNode CurrentDir { get; private set; }

    public string CurrentPath {
        get => _currentPath;
        set {
            var (node, path) = Walk(value, true)!.Value;
            SetCurrent(node, path);
        }
    }

    public DreamObjectSavefile(DreamObjectDefinition objectDefinition) : base(objectDefinition) {
        CurrentDir = _root;
    }

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        var fileArgument = args.GetArgument(0);
        byte[]? fileData = null;
        if (!fileArgument.TryGetValueAsString(out var filename) && fileArgument.TryGetValueAsDreamResource(out var fileResource)) {
            filename = fileResource.ResourcePath;
            // A file made at runtime, such as a savefile read from another savefile
            if (filename == null || fileResource.OnlyInCache) {
                filename = null;
                fileData = fileResource.ResourceData ?? Array.Empty<byte>();
            }
        }

        DreamValue timeout = args.GetArgument(1); //TODO: timeout

        // "name.sav/" opens name.sav
        filename = filename?.TrimEnd('/', '\\');
        if (string.IsNullOrEmpty(filename)) {
            _isTemporary = true;
            filename = Path.GetTempPath() + "tmp_opendream_savefile_" + DateTime.Now.Ticks;
        }

        Resource = DreamResourceManager.LoadResource(filename);
        Resource.ReloadFromDisk();

        // A file that is not an OpenDream savefile reads as empty
        var bytes = fileData ?? Resource.ResourceData;
        var data = bytes == null ? null : Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n");
        if (bytes != null && SavefileByondBinary.IsByond(bytes)) {
            ReadByondBinary(bytes, fileData == null && !_isTemporary ? Resource.ResourcePath : null);
        } else if (data != null && data.StartsWith(SavefileConvert.TextHeader))
            SavefileText.Read(data[SavefileConvert.TextHeader.Length..], _root);
        else if (data != null && SavefileLegacyJson.IsLegacy(data)) {
            // The JSON format of older OpenDream versions. The next save writes the new format; keep a copy.
            if (fileData == null && !_isTemporary && Resource.FilePath != null)
                SavefileLegacyJson.Backup(Resource.FilePath);
            SavefileLegacyJson.Read(data, _root);
        } else if (!_isTemporary && string.IsNullOrEmpty(data)) {
            Flush(); // A named savefile exists from when it is opened
        } else if (!string.IsNullOrEmpty(data)) {
            _readOnly = true; // As BYOND: a file that is not a savefile is not written over
        }

        CurrentDir = _root;
        Savefiles.Add(this);
    }

    /// <summary>A savefile that BYOND wrote. The first Flush() keeps the original as name.byond.bak.</summary>
    private void ReadByondBinary(byte[] bytes, string? path) {
        _sawmill ??= Logger.GetSawmill("opendream.res");
        var result = SavefileByondBinary.Read(bytes, _root);
        _byondOriginal = path;
        _byondLossy = result.Unsupported.Count > 0;
        foreach (var unsupported in result.Unsupported)
            _sawmill.Warning($"BYOND savefile {path}: value of {unsupported} is not supported, read as null");
        if (result.Error == null)
            return;

        string? copy = null;
        try {
            if (path != null)
                copy = SavefileByondBinary.KeepDamaged(path, _root);
        } catch (IOException e) {
            _sawmill.Error($"BYOND savefile {path}: could not copy the damaged file: {e.Message}");
        }

        _sawmill.Error($"BYOND savefile {path} is damaged ({result.Error}); what could be read is kept. Copy of the file: {copy}");
    }

    protected override void HandleDeletion() {
        if (Resource is null)
            return; // Seemingly a long-standing issue, I don't know how to fix this, and it only now appears due to the fact objects always Del() now.
                    // Why we can get here? who knows lol

        Close();
        _dirList?.Delete();
        _dirList = null;
        base.HandleDeletion();
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "cd":
                value = new DreamValue(CurrentPath);
                return true;
            case "eof":
                value = _position >= CurrentDir.Values.Count ? DreamValue.True : DreamValue.False;
                return true;
            case "name":
                value = _name ?? new DreamValue(Resource?.ResourcePath ?? "[no path]");
                return true;
            case "dir":
                _dirList ??= new SavefileDirList(ObjectTree.List.ObjectDefinition, this);
                _dirList.IncRef();
                value = new DreamValue(_dirList);
                return true;
            default:
                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "cd":
                // A cd that is not text is ignored
                if (value.TryGetValueAsString(out var cdTo))
                    CurrentPath = cdTo;
                break;
            case "eof":
                // 0 goes back to the start, a positive number to the end, and a negative number deletes the values
                value.TryGetValueAsFloat(out var eofValue);
                int eof = (int)eofValue;
                if (eof < 0) {
                    CurrentDir.Values.Clear();
                    MarkChanged();
                }

                _position = eof > 0 ? CurrentDir.Values.Count : 0;
                _wroteLast = false;
                break;
            case "name":
                _name = value;
                break;
            case "dir":
                throw new DMException("Cannot write to file.dir.");
            default:
                base.SetVar(varName, value);
                break;
        }
    }

    // A number index reads as null and cannot be written. Any other index that is not text is an error.
    public override DreamValue OperatorIndex(DreamValue index, DMProcState state) {
        if (index.TryGetValueAsString(out var entryName))
            return ReadEntry(entryName);
        if (index.Type == DreamValue.DreamValueType.Float)
            return DreamValue.Null;

        throw new DMException("bad index");
    }

    public override void OperatorIndexAssign(DreamValue index, DMProcState state, DreamValue value) {
        if (!index.TryGetValueAsString(out var entryName))
            throw new DMException(index.Type == DreamValue.DreamValueType.Float ? "index out of bounds" : "bad index");

        WriteEntry(entryName, value);
    }

    /// <summary>savefile &lt;&lt; value: writes at the stream position of the current directory, ending the stream there.</summary>
    public override void OperatorOutput(DreamValue value) {
        CheckWritable();
        if (_position < CurrentDir.Values.Count)
            CurrentDir.Values.RemoveRange(_position, CurrentDir.Values.Count - _position);

        CurrentDir.Values.Add(WithWriteContext(() => WriteValue(CurrentDir, _currentPath, value, true)));
        _position = CurrentDir.Values.Count;
        _wroteLast = true;
        MarkChanged();
    }

    /// <summary>savefile &gt;&gt; var: reads at the stream position of the current directory, or null at the end.</summary>
    [MustDisposeResource]
    public DreamValue OperatorInput() {
        if (_wroteLast) {
            _position = 0;
            _wroteLast = false;
        }

        if (_position >= CurrentDir.Values.Count)
            return DreamValue.Null;

        var saved = CurrentDir.Values[_position++];
        return WithReadContext(() => ReadValue(_currentPath, saved));
    }

    /// <summary>savefile["path"] &gt;&gt; var: the first value at path, which is made if it does not exist.</summary>
    [MustDisposeResource]
    public DreamValue ReadEntry(string entryPath) {
        var (node, path) = Walk(entryPath, true)!.Value;
        return node.Values.Count > 0 ? WithReadContext(() => ReadValue(path, node.Values[0])) : DreamValue.Null;
    }

    /// <summary>savefile["path"] &lt;&lt; value: replaces the values at path, and the objects of the old value.</summary>
    public void WriteEntry(string entryPath, DreamValue value) {
        CheckWritable();
        var (node, path) = Walk(entryPath, true)!.Value;
        node.Values.Clear();
        node.RemoveObjectChildren();
        node.Values.Add(WithWriteContext(() => WriteValue(node, path, value, false)));
        MarkChanged();
    }

    /// <summary>Tracks references during the whole write, so repeated values are only stored once</summary>
    private SaveValue WithWriteContext(Func<SaveValue> write) {
        if (_writtenObjects != null)
            return write();

        _writtenObjects = new Dictionary<DreamObject, string>();
        _written = new Dictionary<object, (string, SaveValue)>();
        try {
            return write();
        } finally {
            foreach (var key in _written.Keys)
                (key as DreamList)?.DecRef();
            _writtenObjects = null;
            _written = null;
        }
    }

    /// <summary>Tracks references during the whole read, so a value that was stored once is only created once</summary>
    private DreamValue WithReadContext(Func<DreamValue> read) {
        if (_readObjects != null)
            return read();

        _readObjects = new Dictionary<string, DreamObject>();
        _readLists = new Dictionary<SaveValue, DreamList>(ReferenceEqualityComparer.Instance);
        try {
            return read();
        } finally {
            foreach (var list in _readLists.Values)
                list.DecRef();
            _readObjects = null;
            _readLists = null;
        }
    }

    public string ExportText(string? path) {
        var target = path == null ? (CurrentDir, _currentPath) : Walk(path, false);
        return target == null ? string.Empty : SavefileText.Write(target.Value.Node, byondForm: true);
    }

    public void ImportText(string? path, string text) {
        var (node, _) = path == null ? (CurrentDir, _currentPath) : Walk(path, true)!.Value;
        SavefileText.Read(text, node, import: true);
        _readOnly = false; // BYOND writes a file that was not a savefile after ImportText()
        MarkChanged();
    }

    public void AddSavefileDir(string index) {
        CheckWritable();
        Walk(index, true);
        MarkChanged();
    }

    public void RemoveSavefileDir(string index) {
        CheckWritable();
        int slash = index.LastIndexOf('/');
        var parent = slash < 0 ? (CurrentDir, _currentPath) : Walk(index[..slash], false);
        if (parent?.Node.RemoveChild(index[(slash + 1)..]) == true)
            MarkChanged();
    }

    public void RenameSavefileDir(string name, string newName) {
        CheckWritable();
        int index = CurrentDir.ChildNames.ToList().IndexOf(name);
        if (index < 0)
            return;
        CurrentDir.RenameChild(index, newName);
        MarkChanged();
    }

    public bool HasDir(string path) => Walk(path, false) != null;

    public void ClearSavefileDirs() {
        CheckWritable();
        CurrentDir.ClearChildren();
        MarkChanged();
    }

    /// <summary>
    /// Flushes all savefiles that have been marked as needing flushing. Basically just used to call Flush() between ticks instead of on every write.
    /// </summary>
    public static void FlushAllUpdates() {
        _sawmill ??= Logger.GetSawmill("opendream.res");
        foreach (DreamObjectSavefile savefile in SavefilesToFlush) {
            try {
                // We need to avoid Flush() recreating a nonexistent file
                if (File.Exists(savefile.Resource!.ResourcePath)) savefile.Flush();
            } catch (Exception e) {
                _sawmill.Error($"Error flushing savefile {savefile.Resource!.ResourcePath}: {e}");
            }
        }

        SavefilesToFlush.Clear();
    }

    public void Close() {
        // Only a changed savefile is written, and Flush() must not recreate a file that was deleted
        if (SavefilesToFlush.Contains(this) && File.Exists(Resource!.ResourcePath)) Flush();
        if (_isTemporary && Resource?.ResourcePath != null) {
            File.Delete(Resource.ResourcePath);
        }

        Savefiles.Remove(this);
        SavefilesToFlush.Remove(this);
    }

    public void Flush() {
        var path = Resource!.ResourcePath!;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        bool byond = DreamResourceManager.SavefileByondFormat;
        if (_byondOriginal != null) {
            // In BYOND's format the file is the same, unless it had values OpenDream does not read
            if (!byond || _byondLossy)
                SavefileByondBinary.Backup(_byondOriginal);
            _byondOriginal = null;
        }

        File.WriteAllBytes(path, SavefileConvert.Encode(_root, byond));
        Resource.ReloadFromDisk();
    }

    /// <summary>The savefile's whole contents, as stored on disk.</summary>
    public byte[] GetData() => SavefileConvert.Encode(_root, DreamResourceManager.SavefileByondFormat);

    public bool Lock() {
        return Resource?.ResourcePath != null;
    }

    public void Unlock() {
    }

    private void MarkChanged() {
        if (!_readOnly)
            SavefilesToFlush.Add(this);
    }

    private void CheckWritable() {
        if (_readOnly)
            throw new DMException("savefile is read-only");
    }

    private void SetCurrent(SaveNode node, string path) {
        CurrentDir = node;
        _currentPath = path;
        _position = 0;
        _wroteLast = false;
    }

    #region Paths

    /// <summary>An absolute path made from basePath and path (which may be relative), with . and .. resolved.</summary>
    public static string CombinePath(string basePath, string path) {
        var parts = path.StartsWith('/') ? new List<string>() : basePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var part in path.Split('/')) {
            if (part is "" or ".")
                continue;
            if (part == "..") {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(part);
        }

        return "/" + string.Join('/', parts);
    }

    /// <summary>
    /// The directory at path, relative to the current directory unless it starts with /. With create, the
    /// directories passed through are made, even ones .. then leaves. Without it, a missing directory gives null.
    /// </summary>
    private (SaveNode Node, string Path)? Walk(string path, bool create) {
        var stack = new List<SaveNode> { _root };
        var names = new List<string>();
        if (!path.StartsWith('/')) {
            foreach (var part in _currentPath.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
                stack.Add(stack[^1].GetOrAddChild(part));
                names.Add(part);
            }
        }

        foreach (var part in path.Split('/')) {
            if (part is "" or ".")
                continue;
            if (part == "..") {
                if (names.Count > 0) {
                    stack.RemoveAt(stack.Count - 1);
                    names.RemoveAt(names.Count - 1);
                }

                continue;
            }

            SaveNode? child;
            if (create)
                child = stack[^1].GetOrAddChild(part);
            else if (!stack[^1].TryGetChild(part, out child))
                return null;

            stack.Add(child);
            names.Add(part);
        }

        return (stack[^1], "/" + string.Join('/', names));
    }

    /// <summary>The path from directory "from" to directory "to", both absolute.</summary>
    private static string RelativePath(string from, string to) {
        var fromParts = from.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var toParts = to.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int common = 0;
        while (common < fromParts.Length && common < toParts.Length && fromParts[common] == toParts[common])
            common++;

        var parts = Enumerable.Repeat("..", fromParts.Length - common).Concat(toParts.Skip(common));
        return string.Join('/', parts);
    }

    #endregion

    #region Values

    /// <summary>
    /// The saved form of value, held by the directory "holder" at holderPath. Objects are stored in new ".N"
    /// subdirectories of holder. A stream write refers to them by absolute path.
    /// </summary>
    private SaveValue WriteValue(SaveNode holder, string holderPath, DreamValue value, bool stream) {
        switch (value.Type) {
            case DreamValue.DreamValueType.Float:
                return new SaveNumber(value.MustGetValueAsFloat());
            case DreamValue.DreamValueType.String:
                return new SaveText(value.MustGetValueAsString());
            case DreamValue.DreamValueType.DreamType: {
                var type = value.MustGetValueAsType();
                if (type == ObjectTree.List || type == ObjectTree.Savefile)
                    throw new DMException("bad file output");
                return new SaveType(type.Path);
            }
            case DreamValue.DreamValueType.DreamResource: {
                var resource = value.MustGetValueAsDreamResource();
                if (WrittenBefore(resource, holderPath) is { } file)
                    return file;

                var name = Path.GetFileName(resource.ResourcePath ?? string.Empty);
                var saved = new SaveFile(name, Path.GetExtension(name), resource.ResourceData ?? Array.Empty<byte>());
                _written![resource] = (holderPath, saved);
                return saved;
            }
            case DreamValue.DreamValueType.Appearance:
                return WriteAppearance(holder, holderPath, value.MustGetValueAsAppearance());
            case DreamValue.DreamValueType.DreamObject:
                if (!value.TryGetValueAsDreamObject(out var dreamObject) || dreamObject == null)
                    return SaveNull.Instance;
                return WriteObject(holder, holderPath, dreamObject, stream);
            case DreamValue.DreamValueType.DreamProc:
                return new SaveType(value.MustGetValueAsProc().ToString());
            default:
                return SaveNull.Instance;
        }
    }

    private SaveRef? WrittenBefore(object value, string holderPath) =>
        _written!.TryGetValue(value, out var written) ? new SaveRef(RelativePath(holderPath, written.Path), written.Saved) : null;

    private SaveValue WriteObject(SaveNode holder, string holderPath, DreamObject dreamObject, bool stream) {
        switch (dreamObject) {
            case DreamList list: {
                if (WrittenBefore(list, holderPath) is { } listRef)
                    return listRef;

                var items = new List<(SaveValue, SaveValue?)>();
                var savedList = new SaveList(items);
                list.IncRef();
                _written![list] = (holderPath, savedList);

                // Every object of the list gets its directory before any is filled, so they can refer to each other
                var listPending = new List<(DreamObject, SaveNode, string)>();
                foreach (var key in list.EnumerateValues()) {
                    SaveValue? assocValue = null;
                    if (list.IsAssociative && list.ContainsKey(key)) {
                        using var assoc = list.GetValue(key);
                        assocValue = WriteListItem(holder, holderPath, assoc, stream, listPending);
                    }

                    items.Add((WriteListItem(holder, holderPath, key, stream, listPending), assocValue));
                }

                foreach (var (pendingObject, dir, dirPath) in listPending)
                    FillObject(pendingObject, dir, dirPath);
                return savedList;
            }
            case DreamObjectFilter filter:
                return WriteFilter(holder, holderPath, filter.Filter);
            case DreamObjectMatrix matrix:
                return new SaveMatrix([matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F]);
            case DreamObjectVector vector:
                return new SaveVector(vector.Is3D
                    ? [(float)vector.X, (float)vector.Y, (float)vector.Z]
                    : [(float)vector.X, (float)vector.Y]);
            case DreamObjectWorld:
                throw new DMException("bad output");
            case DreamObjectRegex regex: {
                using var regexName = regex.GetVariable("name");
                var type = regex.ObjectDefinition.Type;
                throw new DMException($"Failed to write variable {regexName.Stringify()} ({type})._binobj to savefile {Resource?.ResourcePath} The value being written was  ({type}).");
            }
            case DreamObjectSavefile savefile:
                return new SaveFile(Path.GetFileName(savefile.Resource?.ResourcePath ?? string.Empty), ".sav", savefile.GetData()) { Kind = 7 };
        }

        var pending = new List<(DreamObject, SaveNode, string)>();
        var saved = ReserveObject(holder, holderPath, dreamObject, stream, pending);
        foreach (var (pendingObject, dir, dirPath) in pending)
            FillObject(pendingObject, dir, dirPath);
        return saved;
    }

    /// <summary>A list item: an object gets a directory now and is filled later, other values are written now.</summary>
    private SaveValue WriteListItem(SaveNode holder, string holderPath, DreamValue value, bool stream, List<(DreamObject, SaveNode, string)> pending) {
        if (value.TryGetValueAsDreamObject(out var dreamObject) && dreamObject != null &&
            dreamObject is not (DreamList or DreamObjectFilter or DreamObjectMatrix or DreamObjectVector or DreamObjectWorld or DreamObjectRegex or DreamObjectSavefile))
            return ReserveObject(holder, holderPath, dreamObject, stream, pending);
        return WriteValue(holder, holderPath, value, stream);
    }

    /// <summary>
    /// The reference to dreamObject: to where this write already stored it, or to a new ".N" directory of holder,
    /// which is added to pending to be filled.
    /// </summary>
    private SaveValue ReserveObject(SaveNode holder, string holderPath, DreamObject dreamObject, bool stream, List<(DreamObject, SaveNode, string)> pending) {
        _writtenObjects ??= new Dictionary<DreamObject, string>();
        if (_writtenObjects.TryGetValue(dreamObject, out var writtenPath))
            return new SaveObject(RelativePath(holderPath, writtenPath));

        int number = 0;
        while (holder.TryGetChild("." + number, out _))
            number++;

        string name = "." + number;
        var dir = holder.GetOrAddChild(name);
        string dirPath = CombinePath(holderPath, name);
        _writtenObjects[dreamObject] = dirPath;
        pending.Add((dreamObject, dir, dirPath));
        return new SaveObject(stream && holderPath == "/" ? "//" + name : name);
    }

    /// <summary>Stores an object in its directory: its type, then what its Write() writes, with cd at the directory.</summary>
    private void FillObject(DreamObject dreamObject, SaveNode dir, string dirPath) {
        dir.GetOrAddChild("type").Values.Add(new SaveType(dreamObject.ObjectDefinition.Type));
        if (dreamObject is DreamObjectTurf turf) {
            dir.GetOrAddChild("x").Values.Add(new SaveNumber(turf.X));
            dir.GetOrAddChild("y").Values.Add(new SaveNumber(turf.Y));
            dir.GetOrAddChild("z").Values.Add(new SaveNumber(turf.Z));
        } else if (dreamObject is DreamObjectIcon && DreamResourceManager.TryLoadIcon(new DreamValue(dreamObject), out var icon)) {
            dir.GetOrAddChild("icon").Values.Add(new SaveFile(string.Empty, ".dmi", icon.ResourceData ?? Array.Empty<byte>()));
        }

        var (oldDir, oldPath, oldPosition, oldWrote) = (CurrentDir, _currentPath, _position, _wroteLast);
        SetCurrent(dir, dirPath);
        try {
            dreamObject.SpawnProc("Write", null, new DreamValue(this)).Dispose();
        } finally {
            (CurrentDir, _currentPath, _position, _wroteLast) = (oldDir, oldPath, oldPosition, oldWrote);
        }
    }

    /// <summary>The value that saved stands for, held by the directory at holderPath.</summary>
    [MustDisposeResource]
    private DreamValue ReadValue(string holderPath, SaveValue saved) {
        switch (saved) {
            case SaveNumber number:
                return new DreamValue(number.Value);
            case SaveText text:
                return new DreamValue(text.Value);
            case SaveType type:
                if (ObjectTree.TryGetTreeEntry(type.Path, out var treeEntry))
                    return new DreamValue(treeEntry);
                return TryGetProc(type.Path, out var proc) ? new DreamValue(proc) : DreamValue.Null;
            case SaveList list: {
                if (_readLists!.TryGetValue(list, out var readBefore)) {
                    readBefore.IncRef();
                    return new DreamValue(readBefore);
                }

                var result = ObjectTree.CreateList();
                result.IncRef();
                _readLists.Add(list, result);
                foreach (var (key, assoc) in list.Items) {
                    if (assoc == null) {
                        using var keyValue = ReadValue(holderPath, key);
                        result.AddValue(keyValue);
                    } else {
                        // The value is read first, in the order the write counts lists
                        using var assocValue = ReadValue(holderPath, assoc);
                        using var keyValue = ReadValue(holderPath, key);
                        result.SetValue(keyValue, assocValue);
                    }
                }

                return new DreamValue(result);
            }
            case SaveRef reference:
                return ReadValue(CombinePath(holderPath, reference.Path), reference.Target);
            case SaveAppearance look:
                return new DreamValue(ReadAppearance(holderPath, look));
            case SaveObject obj:
                return ReadObject(CombinePath(holderPath, obj.Path));
            case SaveFile file:
                return new DreamValue(LoadFile(file));
            case SaveMatrix matrix:
                var m = matrix.Values;
                return new DreamValue(DreamObjectMatrix.MakeMatrix(ObjectTree, m[0], m[1], m[2], m[3], m[4], m[5]));
            case SaveVector vector: {
                var created = ObjectTree.CreateObject(ObjectTree.Vector);
                created.InitSpawn(new DreamProcArguments(vector.Values.Select(v => new DreamValue(v)).ToArray()));
                return new DreamValue(created);
            }
            default:
                return DreamValue.Null;
        }
    }

    /// <summary>A proc saved by its path, such as "/proc/name" or "/datum/proc/name".</summary>
    private new bool TryGetProc(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DreamProc? proc) {
        proc = null;
        int procAt = path.LastIndexOf("/proc/", StringComparison.Ordinal);
        if (procAt < 0)
            procAt = path.LastIndexOf("/verb/", StringComparison.Ordinal);
        if (procAt < 0)
            return false;

        string name = path[(procAt + 6)..];
        if (procAt == 0)
            return ObjectTree.TryGetGlobalProc(name, out proc);
        return ObjectTree.TryGetTreeEntry(path[..procAt], out var owner) && owner.ObjectDefinition.TryGetProc(name, out proc);
    }

    /// <summary>A stored file: the game's own file of that name when it has the same contents, else a new resource.</summary>
    private DreamResource LoadFile(SaveFile file) {
        if (file.Name.Length > 0 && File.Exists(file.Name)) {
            var existing = DreamResourceManager.LoadResource(file.Name);
            if (existing.ResourceData?.AsSpan().SequenceEqual(file.Data) == true)
                return existing;
        }

        string ext = (file.Ext ?? Path.GetExtension(file.Name)).ToLowerInvariant();
        bool icon = ext is ".dmi" or ".png" or ".bmp";
        // "[f]" is the stored name, as BYOND
        if (file.Name.Length > 0)
            return DreamResourceManager.CreateNamedResource(file.Data, file.Name, icon);
        return icon ? DreamResourceManager.CreateIconResource(file.Data) : DreamResourceManager.CreateResource(file.Data);
    }

    /// <summary>
    /// Creates the object stored at path. Runs New(), then Read() with cd set to its directory. A turf replaces the
    /// one at its x, y and z.
    /// </summary>
    [MustDisposeResource]
    private DreamValue ReadObject(string path) {
        var found = Walk(path, false);
        if (found == null)
            return DreamValue.Null;

        var (dir, dirPath) = found.Value;
        _readObjects ??= new Dictionary<string, DreamObject>();
        {
            if (_readObjects.TryGetValue(dirPath, out var existing)) {
                existing.IncRef();
                return new DreamValue(existing);
            }

            if (!dir.TryGetChild("type", out var typeNode) || typeNode.Values.FirstOrDefault() is not SaveType savedType ||
                !ObjectTree.TryGetTreeEntry(savedType.Path, out var type))
                return DreamValue.Null;

            if (type.ObjectDefinition.IsSubtypeOf(ObjectTree.Turf)) {
                int Coordinate(string name) =>
                    dir.TryGetChild(name, out var node) && node.Values.FirstOrDefault() is SaveNumber number ? (int)number.Value : 0;
                if (!DreamMapManager.TryGetTurfAt(new Vector2i(Coordinate("x"), Coordinate("y")), Coordinate("z"), out var turf))
                    return DreamValue.Null;

                _readObjects[dirPath] = turf;
                DreamMapManager.SetTurf(turf, type.ObjectDefinition, new DreamProcArguments(new DreamValue(turf)));
                turf.IncRef();
                CallRead(turf, dir, dirPath);
                return new DreamValue(turf);
            }

            DreamObject created;
            if (type.ObjectDefinition.IsSubtypeOf(ObjectTree.Icon) && dir.TryGetChild("icon", out var iconNode) &&
                iconNode.Values.FirstOrDefault() is SaveFile iconFile) {
                created = ObjectTree.CreateObject(type);
                created.InitSpawn(new DreamProcArguments([new DreamValue(DreamResourceManager.CreateIconResource(iconFile.Data))]));
                _readObjects[dirPath] = created;
                return new DreamValue(created);
            }

            created = ObjectTree.CreateObject(type);
            _readObjects[dirPath] = created;
            created.InitSpawn(new DreamProcArguments());

            CallRead(created, dir, dirPath);
            return new DreamValue(created);
        }
    }

    /// <summary>Runs the object's Read() with cd set to its directory</summary>
    private void CallRead(DreamObject dreamObject, SaveNode dir, string dirPath) {
        var (oldDir, oldPath, oldPosition, oldWrote) = (CurrentDir, _currentPath, _position, _wroteLast);
        SetCurrent(dir, dirPath);
        try {
            dreamObject.SpawnProc("Read", null, new DreamValue(this)).Dispose();
        } finally {
            (CurrentDir, _currentPath, _position, _wroteLast) = (oldDir, oldPath, oldPosition, oldWrote);
        }
    }

    #endregion

    #region Default Read() and Write()

    /// <summary>The vars of a datum that /datum/Write() stores: not const, tmp or built-in position vars.</summary>
    private static bool IsSavedVar(DreamObjectDefinition definition, string name) {
        if (definition.ConstVariables?.Contains(name) == true || definition.TmpVariables?.Contains(name) == true)
            return false;
        return name is not ("type" or "parent_type" or "vars" or "loc" or "x" or "y" or "z" or "locs"
            or "vis_locs" or "client" or "key" or "ckey" or "verbs" or "appearance" or "pixloc");
    }

    /// <summary>/datum/Write(F): stores each var that differs from its initial value in the current directory.</summary>
    public void WriteVars(DreamObject dreamObject) {
        var definition = dreamObject.ObjectDefinition;
        IEnumerable<string> names = definition.Variables.Keys;
        if (dreamObject is DreamObjectAtom or DreamObjectImage)
            names = names.OrderBy(name => Array.IndexOf(BuiltInOrder, name)); // The game's own vars give -1 and come first

        foreach (string name in names) {
            if (!IsSavedVar(definition, name))
                continue;

            var initial = definition.Variables[name];
            using var current = dreamObject.GetVariable(name);
            if (current.Equals(initial))
                continue;
            // Don't store an atom's built-in lists when they're empty
            if (name is "contents" or "overlays" or "underlays" or "vis_contents" or "filters" &&
                current.TryGetValueAsDreamList(out var builtInList) && builtInList.GetLength() == 0)
                continue;
            // An identity transform is the same as no transform
            if (initial.IsNull && current.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrix) &&
                matrix is { A: 1, B: 0, C: 0, D: 0, E: 1, F: 0 })
                continue;
            if (current.TryGetValueAsDreamObject(out var currentObject) && currentObject != null &&
                currentObject.OperatorEquivalent(initial).IsTruthy())
                continue;

            WriteEntry(name, current);
        }
    }

    /// <summary>/datum/Read(F): sets each var named by a subdirectory of the current directory.</summary>
    public void ReadVars(DreamObject dreamObject) {
        var definition = dreamObject.ObjectDefinition;
        foreach (var name in CurrentDir.ChildNames.ToList()) {
            if (!definition.Variables.ContainsKey(name) || !IsSavedVar(definition, name))
                continue;
            // A directory with no value (made by a read of a missing entry) does not set the var
            if (CurrentDir.TryGetChild(name, out var child) && child.Values.Count == 0)
                continue;

            using var value = name == "transform" && ListAsMatrix(child) is { } matrix ? matrix : ReadEntry(name);
            dreamObject.SetVariable(name, value);
        }
    }

    /// <summary>Reads a transform in BYOND's older list(a,b,c,d,e,f) format</summary>
    private DreamValue? ListAsMatrix(SaveNode? saved) {
        if (saved?.Values[0] is not SaveList { Items: { Count: 6 } items } || items.Any(item => item.Key is not SaveNumber))
            return null;

        var m = items.Select(item => ((SaveNumber)item.Key).Value).ToArray();
        return new DreamValue(DreamObjectMatrix.MakeMatrix(ObjectTree, m[0], m[1], m[2], m[3], m[4], m[5]));
    }

    #endregion
}
