using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Threading.Tasks;
using DMCompiler.DM;
using DMCompiler.Json;
using JetBrains.Annotations;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.DebugAdapter;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Manager.Exceptions;
using Robust.Shared.Utility;
using MethodImplAttribute = System.Runtime.CompilerServices.MethodImplAttribute;
using MethodImplOptions = System.Runtime.CompilerServices.MethodImplOptions;


namespace OpenDreamRuntime.Objects;

public sealed partial class DreamObjectTree {
    public TreeEntry[] Types { get; private set; } = Array.Empty<TreeEntry>();
    public List<DreamProc> Procs { get; } = new();
    public List<string> Strings { get; private set; } = new(); //TODO: Store this somewhere else
    /// <summary>Var and proc names of the code; BYOND has them in its string table</summary>
    public HashSet<string> CodeNames { get; private set; } = new();
    public DreamProc? GlobalInitProc { get; private set; }

    public TreeEntry Root { get; private set; } = default!;
    public TreeEntry List { get; private set; } = default!;
    public TreeEntry AssocList { get; private set; } = default!;
    public TreeEntry World { get; private set; } = default!;
    public TreeEntry Client { get; private set; } = default!;
    public TreeEntry Datum { get; private set; } = default!;
    public TreeEntry Sound { get; private set; } = default!;
    public TreeEntry Matrix { get; private set; } = default!;
    public TreeEntry Exception { get; private set; } = default!;
    public TreeEntry Callee { get; private set; } = default!;
    public TreeEntry Savefile { get; private set; } = default!;
    public TreeEntry Database { get; private set; } = default!;
    public TreeEntry DatabaseQuery { get; private set; } = default!;
    public TreeEntry Regex { get; private set; } = default!;
    public TreeEntry Filter { get; private set; } = default!;
    public TreeEntry Vector { get; private set; } = default!;
    public TreeEntry PixLoc { get; private set; } = default!;
    public TreeEntry Icon { get; private set; } = default!;
    public TreeEntry Image { get; private set; } = default!;
    public TreeEntry MutableAppearance { get; private set; } = default!;
    public TreeEntry Atom { get; private set; } = default!;
    public TreeEntry Area { get; private set; } = default!;
    public TreeEntry Turf { get; private set; } = default!;
    public TreeEntry Movable { get; private set; } = default!;
    public TreeEntry Obj { get; private set; } = default!;
    public TreeEntry Mob { get; private set; } = default!;
    public TreeEntry Generator { get; private set; } = default!;
    /// <summary>/datum/od_grid, a shuttle (OpenDream only). Null when the code was compiled without it.</summary>
    public TreeEntry? OdGrid { get; private set; }
    public TreeEntry Particles { get; private set; } = default!;

    private FrozenDictionary<string, TreeEntry> _pathToType = FrozenDictionary<string, TreeEntry>.Empty;
    private FrozenDictionary<string, int> _globalProcIds = FrozenDictionary<string, int>.Empty;
    private readonly HashSet<string> _builtInProcs = new();

    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private DreamRefManager _refManager = default!;
    [Dependency] private IDreamMapManager _dreamMapManager = default!;
    [Dependency] private IDreamDebugManager _dreamDebugManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private DreamResourceManager _dreamResourceManager = default!;
    [Dependency] private WalkManager _walkManager = default!;
    [Dependency] private ISerializationManager _serializationManager = default!;
    [Dependency] private ProcScheduler _procScheduler = default!;
    private ServerAppearanceSystem? _appearanceSystem;
    private TransformSystem? _transformSystem;
    private PvsOverrideSystem? _pvsOverrideSystem;
    private MetaDataSystem? _metaDataSystem;
    private ServerVerbSystem? _verbSystem;
    private ServerDreamParticlesSystem? _particlesSystem;

    public void LoadJson(DreamCompiledJson json) {
        var types = json.Types;
        if (types.Length == 0 || types[0].Path != "/")
            throw new ArgumentException("The first type must be root!", nameof(json));

        Root = new("/", 0);

        _entitySystemManager.TryGetEntitySystem(out _appearanceSystem);
        _entitySystemManager.TryGetEntitySystem(out _transformSystem);
        _entitySystemManager.TryGetEntitySystem(out _pvsOverrideSystem);
        _entitySystemManager.TryGetEntitySystem(out _metaDataSystem);
        _entitySystemManager.TryGetEntitySystem(out _verbSystem);
        _entitySystemManager.TryGetEntitySystem(out _particlesSystem);

        Strings = json.Strings;

        // BYOND keeps var and proc names in the string table: Byond_GetStrId("varname") finds them (auxmos needs it)
        CodeNames = new();
        foreach (var type in types) {
            if (type.Variables != null)
                CodeNames.UnionWith(type.Variables.Keys);
            if (type.GlobalVariables != null)
                CodeNames.UnionWith(type.GlobalVariables.Keys);
        }

        if (json.Procs != null) {
            foreach (var proc in json.Procs)
                CodeNames.Add(proc.Name);
        }

        if (json.GlobalInitProc is { } initProcDef) {
            GlobalInitProc = new DMProc(0, Root, initProcDef, "<global init>", _dreamManager, _refManager, _atomManager, _dreamMapManager, _dreamDebugManager, _dreamResourceManager, this, _procScheduler, _verbSystem);
        } else {
            GlobalInitProc = null;
        }

        var procs = json.Procs;
        var globalProcs = json.GlobalProcs;

        LoadTypesFromJson(types, procs, globalProcs);
    }

    public TreeEntry GetTreeEntry(string path) {
        if (!_pathToType.TryGetValue(path, out TreeEntry? type)) {
            throw new DMException($"Object '{path}' does not exist");
        }

        return type;
    }

    public TreeEntry GetTreeEntry(int typeId) {
        return Types[typeId];
    }

    public bool TryGetTreeEntry(string path, [NotNullWhen(true)] out TreeEntry? treeEntry) {
        return _pathToType.TryGetValue(path, out treeEntry);
    }

    public DreamObjectDefinition GetObjectDefinition(int typeId) {
        return GetTreeEntry(typeId).ObjectDefinition;
    }

    public bool TryGetGlobalProc(string name, [NotNullWhen(true)] out DreamProc? globalProc) {
        globalProc = _globalProcIds.TryGetValue(name, out int procId) ? Procs[procId] : null;

        return (globalProc != null);
    }

    /// <summary>Finds a proc by a path like "/proc/foo" or "/datum/verb/foo"</summary>
    public bool TryGetProcByPath(string path, [NotNullWhen(true)] out DreamProc? proc) {
        proc = null;

        var isVerb = false;
        var nameStart = path.IndexOf("/proc/", StringComparison.Ordinal);
        var typeEnd = nameStart;
        if (nameStart != -1) {
            nameStart += "/proc/".Length;
        } else {
            typeEnd = path.IndexOf("/verb/", StringComparison.Ordinal);
            if (typeEnd == -1)
                return false;

            nameStart = typeEnd + "/verb/".Length;
            isVerb = true;
        }

        var name = path.Substring(nameStart);
        DreamProc? found;
        if (typeEnd == 0) {
            // BYOND doesn't find its own global procs by path
            if (_builtInProcs.Contains(name) || !TryGetGlobalProc(name, out found))
                return false;
        } else {
            // Not TryGetProc(), that includes inherited procs
            if (!TryGetTreeEntry(path.Substring(0, typeEnd), out var type) || type == Root ||
                !type.ObjectDefinition.Procs.TryGetValue(name, out var procId))
                return false;

            found = Procs[procId];
        }

        if (found.IsVerb != isVerb)
            return false;

        proc = found;
        return true;
    }

    public IEnumerable<TreeEntry> GetAllDescendants(TreeEntry treeEntry) {
        yield return treeEntry;

        if (treeEntry.InheritingTypes is not null) {
            foreach (int typeId in treeEntry.InheritingTypes) {
                TreeEntry type = Types[typeId];
                IEnumerator<TreeEntry> typeChildren = GetAllDescendants(type).GetEnumerator();

                while (typeChildren.MoveNext()) yield return typeChildren.Current;

                typeChildren.Dispose();
            }
        }
    }

    /// <remarks>
    /// It is the job of whatever calls this function to then initialize the object! <br/>
    /// (by calling the result of <see cref="DreamObject.InitProc(DreamThread, DreamObject?, DreamProcArguments)"/> or <see cref="DreamObject.InitSpawn(DreamProcArguments)"/>)
    /// </remarks>
    // Which object class a type instantiates as, decided once per type: new on a plain datum otherwise ran
    // through every special type check below each time
    private enum ObjectKind : byte {
        Unclassified, List, AssocList, Savefile, DatabaseQuery, Database, Matrix, Sound, Regex, Image, Icon,
        Filter, Mob, Movable, Area, Atom, Particles, Client, Turf, Exception, Callee, Vector, Pixloc, Generator, OdGrid, Datum
    }

    private ObjectKind Classify(TreeEntry type) {
        if (type == List) return ObjectKind.List;
        if (type == AssocList) return ObjectKind.AssocList;
        if (type == Savefile) return ObjectKind.Savefile;

        var def = type.ObjectDefinition;
        if (def.IsSubtypeOf(DatabaseQuery)) return ObjectKind.DatabaseQuery;
        if (def.IsSubtypeOf(Database)) return ObjectKind.Database;
        if (def.IsSubtypeOf(Matrix)) return ObjectKind.Matrix;
        if (def.IsSubtypeOf(Sound)) return ObjectKind.Sound;
        if (def.IsSubtypeOf(Regex)) return ObjectKind.Regex;
        if (def.IsSubtypeOf(Image)) return ObjectKind.Image;
        if (def.IsSubtypeOf(Icon)) return ObjectKind.Icon;
        if (def.IsSubtypeOf(Filter)) return ObjectKind.Filter;
        if (def.IsSubtypeOf(Mob)) return ObjectKind.Mob;
        if (def.IsSubtypeOf(Movable)) return ObjectKind.Movable;
        if (def.IsSubtypeOf(Area)) return ObjectKind.Area;
        if (def.IsSubtypeOf(Atom)) return ObjectKind.Atom;
        if (def.IsSubtypeOf(Particles)) return ObjectKind.Particles;
        if (def.IsSubtypeOf(Client)) return ObjectKind.Client;
        if (def.IsSubtypeOf(Turf)) return ObjectKind.Turf;
        if (def.IsSubtypeOf(Exception)) return ObjectKind.Exception;
        if (def.IsSubtypeOf(Callee)) return ObjectKind.Callee;
        if (def.IsSubtypeOf(Vector)) return ObjectKind.Vector;
        if (def.IsSubtypeOf(PixLoc)) return ObjectKind.Pixloc;
        if (def.IsSubtypeOf(Generator)) return ObjectKind.Generator;
        if (OdGrid != null && def.IsSubtypeOf(OdGrid)) return ObjectKind.OdGrid;
        return ObjectKind.Datum;
    }

    public DreamObject CreateObject(TreeEntry type) {
        var kind = (ObjectKind)type.ObjectKind;
        if (kind == ObjectKind.Unclassified)
            type.ObjectKind = (byte)(kind = Classify(type));

        var def = type.ObjectDefinition;
        return kind switch {
            ObjectKind.List => CreateList(),
            ObjectKind.AssocList => CreateAssocList(),
            ObjectKind.Savefile => new DreamObjectSavefile(Savefile.ObjectDefinition),
            ObjectKind.DatabaseQuery => new DreamObjectDatabaseQuery(def),
            ObjectKind.Database => new DreamObjectDatabase(def),
            ObjectKind.Matrix => new DreamObjectMatrix(def),
            ObjectKind.Sound => new DreamObjectSound(def),
            ObjectKind.Regex => new DreamObjectRegex(def),
            ObjectKind.Image => new DreamObjectImage(def),
            ObjectKind.Icon => new DreamObjectIcon(def),
            ObjectKind.Filter => new DreamObjectFilter(def),
            ObjectKind.Mob => new DreamObjectMob(def),
            ObjectKind.Movable => new DreamObjectMovable(def),
            ObjectKind.Area => new DreamObjectArea(def),
            ObjectKind.Atom => new DreamObjectAtom(def),
            ObjectKind.Particles => new DreamObjectParticles(def),
            ObjectKind.Client => throw new DMException("Cannot create objects of type /client"),
            ObjectKind.Turf => throw new DMException("New turfs must be created by the map manager"),
            ObjectKind.Exception => new DreamObjectException(def),
            ObjectKind.Callee => new DreamObjectCallee(def),
            ObjectKind.Vector => new DreamObjectVector(def),
            ObjectKind.Pixloc => new DreamObjectPixloc(def),
            ObjectKind.Generator => new DreamObjectGenerator(def),
            ObjectKind.OdGrid => new DreamObjectGrid(def),
            _ => new DreamObject(def)
        };
    }

    public T CreateObject<T>(TreeEntry type) where T : DreamObject {
        return (T)CreateObject(type);
    }

    // TODO: Maybe in the future, DreamList could be made not a DreamObject so this doesn't have to be done through the object tree?
    public DreamList CreateList(int size = 0) {
        return new DreamList(List.ObjectDefinition, size);
    }

    public DreamList CreateList(string[] elements) {
        DreamList list = CreateList(elements.Length);

        foreach (string value in elements) {
            list.AddValue(new DreamValue(value));
        }

        return list;
    }

    public DreamAssocList CreateAssocList(int size = 0) {
        return new DreamAssocList(AssocList.ObjectDefinition, size);
    }

    [MustDisposeResource]
    public DreamValue GetDreamValueFromJsonElement(object? value) {
        if (value == null) return DreamValue.Null;

        JsonElement jsonElement = (JsonElement)value;
        switch (jsonElement.ValueKind) {
            case JsonValueKind.String:
                var str = jsonElement.GetString();
                if (str == null)
                    throw new NullNotAllowedException();

                return new DreamValue(str);
            case JsonValueKind.Number:
                return new DreamValue(jsonElement.GetSingle());
            case JsonValueKind.Object: {
                JsonVariableType variableType = (JsonVariableType)jsonElement.GetProperty("type").GetByte();

                switch (variableType) {
                    case JsonVariableType.Resource: {
                        var resourcePath = jsonElement.GetProperty("resourcePath").GetString();
                        if (resourcePath == null)
                            throw new NullNotAllowedException();

                        var resM = IoCManager.Resolve<DreamResourceManager>();
                        DreamResource resource = resM.LoadResource(resourcePath);

                        return new DreamValue(resource);
                    }
                    case JsonVariableType.Type:
                        JsonElement typeValue = jsonElement.GetProperty("value");

                        return new DreamValue(Types[typeValue.GetInt32()]);
                    case JsonVariableType.Proc:
                        return new DreamValue(Procs[jsonElement.GetProperty("value").GetInt32()]);
                    case JsonVariableType.List: {
                        DreamList list = CreateList();

                        if (jsonElement.TryGetProperty("values", out JsonElement values)) {
                            foreach (JsonElement listValue in values.EnumerateArray()) {
                                if (listValue.ValueKind == JsonValueKind.Object &&
                                    !listValue.TryGetProperty("type", out _)) {
                                    if (!listValue.TryGetProperty("key", out var jsonKey) ||
                                        !listValue.TryGetProperty("value", out var jsonValue))
                                        throw new Exception("List value was missing a key or value property");

                                    using var listKey = GetDreamValueFromJsonElement(jsonKey);
                                    using var dreamValue = GetDreamValueFromJsonElement(jsonValue);

                                    list.SetValue(listKey, dreamValue, allowGrowth: true);
                                } else {
                                    using var dreamValue = GetDreamValueFromJsonElement(listValue);

                                    list.AddValue(dreamValue);
                                }
                            }
                        }

                        return new DreamValue(list);
                    }
                    case JsonVariableType.AList: {
                        DreamAssocList aList = CreateAssocList();

                        if (jsonElement.TryGetProperty("values", out JsonElement values)) {
                            foreach (JsonElement listValue in values.EnumerateArray()) {
                                if (listValue.ValueKind != JsonValueKind.Object ||
                                    !listValue.TryGetProperty("key", out var jsonKey) ||
                                    !listValue.TryGetProperty("value", out var jsonValue)) {
                                    throw new Exception("AList value was missing a key or value property");
                                }

                                using var listKey = GetDreamValueFromJsonElement(jsonKey);
                                using var dreamValue = GetDreamValueFromJsonElement(jsonValue);

                                aList.SetValue(listKey, dreamValue);
                            }
                        }

                        return new DreamValue(aList);
                    }
                    case JsonVariableType.PositiveInfinity:
                        return new DreamValue(float.PositiveInfinity);
                    case JsonVariableType.NegativeInfinity:
                        return new DreamValue(float.NegativeInfinity);
                    default:
                        throw new Exception($"Invalid variable type ({variableType})");
                }
            }
            default:
                throw new Exception($"Invalid value kind for dream value ({jsonElement.ValueKind})");
        }
    }

    private void LoadTypesFromJson(DreamTypeJson[] types, ProcDefinitionJson[]? procs, int[]? globalProcs) {
        Types = new TreeEntry[types.Length];

        //First pass: Create types and set them up for initialization
        Types[0] = Root;
        var pathToType = new Dictionary<string, TreeEntry>(types.Length) {
            [Root.Path] = Root
        };
        for (int i = 1; i < Types.Length; i++) {
            var path = types[i].Path;
            var type = new TreeEntry(path, i);

            Types[i] = type;
            pathToType[path] = type;
        }

        _pathToType = pathToType.ToFrozenDictionary();

        World = GetTreeEntry("/world");
        List = GetTreeEntry("/list");
        AssocList = GetTreeEntry("/alist");
        Client = GetTreeEntry("/client");
        Datum = GetTreeEntry("/datum");
        Sound = GetTreeEntry("/sound");
        Matrix = GetTreeEntry("/matrix");
        Exception = GetTreeEntry("/exception");
        Callee = GetTreeEntry("/callee");
        Savefile = GetTreeEntry("/savefile");
        Database = GetTreeEntry("/database");
        DatabaseQuery = GetTreeEntry("/database/query");
        Regex = GetTreeEntry("/regex");
        Filter = GetTreeEntry("/dm_filter");
        Vector = GetTreeEntry("/vector");
        PixLoc = GetTreeEntry("/pixloc");
        Icon = GetTreeEntry("/icon");
        Image = GetTreeEntry("/image");
        MutableAppearance = GetTreeEntry("/mutable_appearance");
        Atom = GetTreeEntry("/atom");
        Area = GetTreeEntry("/area");
        Turf = GetTreeEntry("/turf");
        Movable = GetTreeEntry("/atom/movable");
        Obj = GetTreeEntry("/obj");
        Mob = GetTreeEntry("/mob");
        Particles = GetTreeEntry("/particles");
        Generator = GetTreeEntry("/generator");
        OdGrid = TryGetTreeEntry("/datum/od_grid", out var odGrid) ? odGrid : null;

        // Load procs first so types can set their init proc's super proc
        LoadProcsFromJson(procs, globalProcs);

        //Second pass: Set each type's parent and children
        for (int i = 0; i < Types.Length; i++) {
            DreamTypeJson jsonType = types[i];
            TreeEntry type = Types[i];

            if (jsonType.Parent != null) {
                TreeEntry parent = Types[jsonType.Parent.Value];
                parent.InheritingTypes ??= new List<int>(1);
                parent.InheritingTypes.Add(i);
                type.ParentEntry = parent;
            }
        }

        //Third pass: Load each type's vars and procs
        //This must happen top-down from the root of the object tree for inheritance to work
        //Thus, the enumeration of GetAllDescendants()
        var mapSystem = _entitySystemManager.GetEntitySystem<SharedMapSystem>();
        uint treeIndex = 0;
        foreach (TreeEntry type in GetAllDescendants(Root)) {
            int typeId = type.Id;
            DreamTypeJson jsonType = types[typeId];
            var definition = new DreamObjectDefinition(_dreamManager, _refManager, this, _atomManager, _dreamMapManager, mapSystem, _dreamResourceManager, _walkManager, _entityManager, _serializationManager, _appearanceSystem, _transformSystem, _pvsOverrideSystem, _metaDataSystem, _verbSystem, _particlesSystem, type);

            type.ObjectDefinition = definition;
            type.TreeIndex = treeIndex++;

            LoadVariablesFromJson(definition, jsonType);

            if (jsonType.Procs != null) {
                foreach (var procList in jsonType.Procs) {
                    foreach (var procId in procList) {
                        var proc = Procs[procId];

                        definition.SetProcDefinition(proc.Name, procId);
                    }
                }
            }

            if (jsonType.Verbs != null) {
                foreach (var verbName in jsonType.Verbs) {
                    var verb = definition.GetProc(verbName);
                    definition.SetVerb(verb.Name, verb.Id);
                }
            }

            if (jsonType.InitProc != null) {
                var initProc = Procs[jsonType.InitProc.Value];
                if (definition.InitializationProc != null)
                    initProc.SuperProc = Procs[definition.InitializationProc.Value];
                definition.InitializationProc = jsonType.InitProc.Value;
            }
        }

        // Fourth pass: Set every TreeEntry's ChildrenCount
        foreach (TreeEntry type in TraversePostOrder(Root)) {
            if (type.ParentEntry != null)
                type.ParentEntry.ChildCount += type.ChildCount + 1;
        }

        // Fifth pass: Set atom's name and text
        foreach (TreeEntry type in GetAllDescendants(Atom)) {
            if (type.ObjectDefinition.Variables["name"].IsNull)
                type.ObjectDefinition.SetVariableDefinition("name", new(type.Name.Replace("_", " ")));

            if (type.ObjectDefinition.Variables["text"].IsNull && type.ObjectDefinition.Variables["name"].TryGetValueAsString(out var name)) {
                type.ObjectDefinition.SetVariableDefinition("text", new DreamValue(string.IsNullOrEmpty(name) ? string.Empty : name[..1]));
            }
        }

        // Register verbs
        if (_verbSystem != null) {
            foreach (DreamProc proc in Procs) {
                if (!proc.IsVerb)
                    continue;

                _verbSystem.RegisterVerb(proc);
            }
        }
    }

    private void LoadVariablesFromJson(DreamObjectDefinition objectDefinition, DreamTypeJson jsonObject) {
        if (jsonObject.Variables != null) {
            foreach (var jsonVariable in jsonObject.Variables) {
                using var value = GetDreamValueFromJsonElement(jsonVariable.Value);

                objectDefinition.SetVariableDefinition(jsonVariable.Key, value);

                // The nearest type that sets a var decides whether its initial value is a runtime one
                objectDefinition.SetRuntimeInitVariable(jsonVariable.Key, jsonObject.RuntimeInitVariables?.Contains(jsonVariable.Key) == true);
            }
        }

        if (jsonObject.GlobalVariables != null) {
            foreach (KeyValuePair<string, int> jsonGlobalVariable in jsonObject.GlobalVariables) {
                objectDefinition.AddGlobalVariable(jsonGlobalVariable.Key, jsonGlobalVariable.Value);
            }
        }

        if (jsonObject.ConstVariables != null) {
            foreach (string jsonConstVariable in jsonObject.ConstVariables) {
                objectDefinition.AddConstVariable(jsonConstVariable);
            }
        }

        if(jsonObject.TmpVariables != null) {
            foreach (string jsonTmpVariable in jsonObject.TmpVariables) {
                objectDefinition.AddTmpVariable(jsonTmpVariable);
            }
        }
    }

    public DreamProc LoadProcJson(int id, ProcDefinitionJson procDefinition) {
        TreeEntry owningType = Types[procDefinition.OwningTypeId];
        return new DMProc(id, owningType, procDefinition, null, _dreamManager, _refManager,
            _atomManager, _dreamMapManager, _dreamDebugManager, _dreamResourceManager, this, _procScheduler, _verbSystem);
    }

    private void LoadProcsFromJson(ProcDefinitionJson[]? jsonProcs, int[]? jsonGlobalProcs) {
        Procs.Clear();
        _builtInProcs.Clear();
        if (jsonProcs != null) {
            Procs.EnsureCapacity(jsonProcs.Length);

            foreach (var procJson in jsonProcs) {
                var proc = LoadProcJson(Procs.Count, procJson);

                Procs.Add(proc);
            }
        }

        if (jsonGlobalProcs != null) {
            Dictionary<string, int> globalProcIds = new(jsonGlobalProcs.Length);

            foreach (var procId in jsonGlobalProcs) {
                var proc = Procs[procId];

                globalProcIds.Add(proc.Name, procId);
                if ((proc.Attributes & ProcAttributes.BuiltIn) != 0)
                    _builtInProcs.Add(proc.Name);
            }

            _globalProcIds = globalProcIds.ToFrozenDictionary();
        }
    }

    public IReadOnlyDictionary<string, int> GlobalProcIds => _globalProcIds;

    /// <summary>A hot reload adds a type under one that exists or was just added; its vars and procs come after</summary>
    public TreeEntry HotReloadAddType(string path, TreeEntry parent) {
        var type = new TreeEntry(path, Types.Length);
        var types = Types;
        Array.Resize(ref types, types.Length + 1);
        types[^1] = type;
        Types = types;
        parent.InheritingTypes ??= new List<int>(1);
        parent.InheritingTypes.Add(type.Id);
        type.ParentEntry = parent;
        var mapSystem = _entitySystemManager.GetEntitySystem<SharedMapSystem>();
        type.ObjectDefinition = new DreamObjectDefinition(_dreamManager, _refManager, this, _atomManager, _dreamMapManager, mapSystem,
            _dreamResourceManager, _walkManager, _entityManager, _serializationManager, _appearanceSystem, _transformSystem,
            _pvsOverrideSystem, _metaDataSystem, _verbSystem, _particlesSystem, type);
        var pathToType = new Dictionary<string, TreeEntry>(_pathToType) { [path] = type };
        _pathToType = pathToType.ToFrozenDictionary();
        return type;
    }

    public void HotReloadLoadVariables(TreeEntry type, DreamTypeJson json) => LoadVariablesFromJson(type.ObjectDefinition, json);

    /// <summary>After types were added: the tree's indexes again</summary>
    public void HotReloadFinishTypes() {
        uint treeIndex = 0;
        foreach (TreeEntry type in GetAllDescendants(Root)) {
            type.TreeIndex = treeIndex++;
            type.ChildCount = 0;
        }

        foreach (TreeEntry type in TraversePostOrder(Root)) {
            if (type.ParentEntry != null)
                type.ParentEntry.ChildCount += type.ChildCount + 1;
        }
    }

    /// <summary>A hot reload added or removed global procs</summary>
    public void HotReloadSetGlobalProcIds(Dictionary<string, int> ids) {
        _globalProcIds = ids.ToFrozenDictionary();
    }

    internal NativeProc CreateNativeProc(TreeEntry owningType, NativeProc.HandlerFn func) {
        var (name, defaultArgumentValues, argumentNames) = NativeProc.GetNativeInfo(func);
        var proc = new NativeProc(Procs.Count, owningType, name, argumentNames, defaultArgumentValues, func, _dreamManager, _refManager, _atomManager, _dreamMapManager, _dreamResourceManager, _walkManager, this);

        Procs.Add(proc);
        return proc;
    }

    private AsyncNativeProc CreateAsyncNativeProc(TreeEntry owningType, Func<AsyncNativeProc.AsyncNativeProcState, Task<DreamValue>> func) {
        var (name, defaultArgumentValues, argumentNames) = NativeProc.GetNativeInfo(func);
        var proc = new AsyncNativeProc(Procs.Count, owningType, name, argumentNames, defaultArgumentValues, func);

        Procs.Add(proc);
        return proc;
    }

    /// <summary>The json has no global proc for a native proc of this runtime: it is from another DMCompiler</summary>
    public sealed class MissingNativeProcException(string procName) : Exception($"No global proc {procName}") {
        public readonly string ProcName = procName;
    }

    private int GlobalNativeProcId(string name) {
        if (!_globalProcIds.TryGetValue(name, out var id))
            throw new MissingNativeProcException(name);

        return id;
    }

    internal void SetGlobalNativeProc(NativeProc.HandlerFn func) {
        var (name, defaultArgumentValues, argumentNames) = NativeProc.GetNativeInfo(func);
        var proc = new NativeProc(GlobalNativeProcId(name), Root, name, argumentNames, defaultArgumentValues, func, _dreamManager, _refManager, _atomManager, _dreamMapManager, _dreamResourceManager, _walkManager, this);

        Procs[proc.Id] = proc;
    }

    public void SetGlobalNativeProc(Func<AsyncNativeProc.AsyncNativeProcState, Task<DreamValue>> func) {
        var (name, defaultArgumentValues, argumentNames) = NativeProc.GetNativeInfo(func);
        var proc = new AsyncNativeProc(GlobalNativeProcId(name), Root, name, argumentNames, defaultArgumentValues, func);

        Procs[proc.Id] = proc;
    }

    internal void SetNativeProc(TreeEntry type, NativeProc.HandlerFn func) {
        var proc = CreateNativeProc(type, func);

        type.ObjectDefinition.SetProcDefinition(proc.Name, proc.Id);
    }

    public void SetNativeProc(TreeEntry type, Func<AsyncNativeProc.AsyncNativeProcState, Task<DreamValue>> func) {
        var proc = CreateAsyncNativeProc(type, func);

        type.ObjectDefinition.SetProcDefinition(proc.Name, proc.Id);
    }

    /// <summary>
    /// Enumerate the inheritance tree in post-order
    /// </summary>
    private IEnumerable<TreeEntry> TraversePostOrder(TreeEntry from) {
        if (from.InheritingTypes is not null) {
            foreach (int typeId in from.InheritingTypes) {
                TreeEntry type = Types[typeId];
                using IEnumerator<TreeEntry> typeChildren = TraversePostOrder(type).GetEnumerator();

                while (typeChildren.MoveNext()) yield return typeChildren.Current;
            }
        }

        yield return from;
    }
}

public sealed class TreeEntry {
    public readonly string Name;
    public readonly string Path;
    public readonly int Id;
    public DreamObjectDefinition ObjectDefinition = default!;
    public TreeEntry? ParentEntry;
    public List<int>? InheritingTypes;

    /// <summary>
    /// This node's index in the inheritance tree based on a depth-first search<br/>
    /// Useful for quickly determining inheritance
    /// </summary>
    public uint TreeIndex;

    /// <summary>
    /// The total amount of children this node has
    /// </summary>
    public uint ChildCount;

    /// <summary>Objects of exactly this type that exist now</summary>
    public int LiveCount;

    /// <summary>Cached by <see cref="DreamObjectTree.CreateObject(TreeEntry)"/>; 0 until first created</summary>
    public byte ObjectKind;

    public TreeEntry(string path, int id) {
        int lastSlash = path.LastIndexOf('/');

        Name = (lastSlash != -1) ? path.Substring(lastSlash + 1) : path;
        Path = path;
        Id = id;
    }

    public bool TryGetTypeVar(string field, out DreamValue value) {
        switch(field) {
            case "parent_type":
                if(ParentEntry == null || ParentEntry == ObjectDefinition.ObjectTree.Root)
                    value = DreamValue.Null;
                else
                    value = new(ParentEntry);
                return true;
            case "type":
                value = new(this);
                return true;
            case "vars":
                // Unimplemented
                value = DreamValue.Null;
                return false;
            default:
                var success =
                    (ObjectDefinition.Variables.TryGetValue(field, out value)) ||
                    (ObjectDefinition.GlobalVariables.TryGetValue(field, out var globalIndex)) && ObjectDefinition.DreamManager.Globals.TryGetValue(globalIndex, out value);

                value.IncRef(); // globals
                return success;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSubtypeOf(TreeEntry ancestor) {
        // Unsigned underflow is desirable here
        return (TreeIndex - ancestor.TreeIndex) <= ancestor.ChildCount;
    }

    public override string ToString() {
        return Path;
    }
}
