using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Web;
using DMCompiler.Bytecode;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using OpenDreamShared.Network.Messages;
using Robust.Server.GameStates;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Utility;
using SpaceWizards.Sodium;

namespace OpenDreamRuntime;

public sealed partial class DreamConnection {
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private DreamRefManager _refManager = default!;
    [Dependency] private DreamObjectTree _objectTree = default!;
    [Dependency] private DreamResourceManager _resourceManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private ISharedPlayerManager _playerManager = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _config = default!;

    private readonly ServerScreenOverlaySystem? _screenOverlaySystem;
    private readonly ServerClientImagesSystem? _clientImagesSystem;
    private readonly ServerVerbSystem? _verbSystem;

    [ViewVariables] private readonly Dictionary<string, List<(string, string, string?)>> _statPanels = new();
    [ViewVariables] private bool _currentlyUpdatingStat;
    [ViewVariables] public TimeSpan? LastClickTime { get; set; }

    [ViewVariables] public ICommonSession? Session { get; private set; }

    [ViewVariables] public DreamObjectClient? Client { get; private set; }
    [ViewVariables] public string Key { get; }

    [ViewVariables] public DreamObjectMob? Mob {
        get => _mob;
        set {
            if (_mob == value)
                return;

            var oldMob = _mob;
            var oldConnection = value?.Connection;
            SetClientMob(value);

            if(oldConnection is not null) {
                oldConnection.Client?.HardDelete(); // TODO: This should tell you why you disconnected
                _mob!.SpawnProc("Logout").Dispose();
            }

            oldMob?.SpawnProc("Logout").Dispose();
            _mob?.SpawnProc("Login", usr: _mob).Dispose();
        }
    }

    /// <summary>client.eye: a movable, or a turf (TGMC rappel and camera views)</summary>
    [ViewVariables] public DreamObjectAtom? Eye {
        get;
        set {
            value?.IncRef();
            field?.DecRef();
            field = value;
            if (Session != null)
                _playerManager.SetAttachedEntity(Session, EyeEntity(field));
        }
    }

    // The view is attached to this when the eye is a turf or an atom that another player is already attached to
    private EntityUid _eyeMarker;

    private EntityUid? EyeEntity(DreamObjectAtom? eye) {
        if (eye is DreamObjectTurf turf) {
            var level = IoCManager.Resolve<Map.IDreamMapManager>().GetZLevelEntity(turf.Z);
            return PlaceEyeMarker(new EntityCoordinates(level, new Vector2(turf.X, turf.Y)));
        }

        var entity = (eye as DreamObjectMovable)?.Entity;
        // Only one player can be attached to an entity, and the mob's own player has priority
        if (_entityManager.TryGetComponent(entity, out ActorComponent? actor) && actor.PlayerSession is { } other && other != Session) {
            if (eye != Mob)
                return PlaceEyeMarker(new EntityCoordinates(entity.Value, Vector2.Zero));

            var watcher = _dreamManager.GetConnectionBySession(other);
            _playerManager.SetAttachedEntity(other, watcher.PlaceEyeMarker(new EntityCoordinates(entity.Value, Vector2.Zero)));
        }

        if (_eyeMarker.IsValid()) {
            _entityManager.QueueDeleteEntity(_eyeMarker);
            _eyeMarker = EntityUid.Invalid;
        }

        return entity;
    }

    private EntityUid PlaceEyeMarker(EntityCoordinates place) {
        if (_eyeMarker.IsValid() && !_entityManager.Deleted(_eyeMarker))
            _entityManager.System<SharedTransformSystem>().SetCoordinates(_eyeMarker, place);
        else
            _eyeMarker = _entityManager.SpawnAttachedTo(null, place);
        return _eyeMarker;
    }

    [ViewVariables]
    public DreamValue StatObj { get; set; } // This can be just any DreamValue. Only atoms will function though.

    [ViewVariables] private string? _outputStatPanel;
    [ViewVariables] private string? _selectedStatPanel;
    [ViewVariables] private readonly Dictionary<int, Action<DreamValue>> _promptEvents = new();
    [ViewVariables] private int _nextPromptEvent = 1;
    private readonly Dictionary<string, DreamResource> _permittedBrowseRscFiles = new();
    private readonly HashSet<string> _pendingBrowseRscRequests = new();
    private DreamObjectMob? _mob;

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.connection");

    private static string NormalizeBrowseRscFilename(string filename) {
        // BYOND's browse_rsc() cache uses the final filename even if a path was supplied.
        return new ResPath(filename).Filename;
    }

    public string? SelectedStatPanel {
        get => _selectedStatPanel;
        set {
            _selectedStatPanel = value;

            var msg = new MsgSelectStatPanel() { StatPanel = value ?? string.Empty };
            Send(msg);
        }
    }

    public DreamConnection(string key) {
        IoCManager.InjectDependencies(this);
        Key = key;

        _entitySystemManager.TryGetEntitySystem(out _screenOverlaySystem);
        _entitySystemManager.TryGetEntitySystem(out _clientImagesSystem);
        _entitySystemManager.TryGetEntitySystem(out _verbSystem);
    }

    // output() text and sounds wait here and go as one message (MsgBatch) when the tick ends (MISC-21): each was a
    // reliable message of its own, and Lidgren lets 64 wait for their ack. Other messages send the waiting ones
    // first, so the order of this connection's messages stays the same.
    private readonly List<NetMessage> _batch = new();

    private void Send(NetMessage msg) {
        FlushBatch();
        Session?.Channel.SendMessage(msg);
    }

    private void SendBatched(NetMessage msg) {
        lock (_batch) {
            _batch.Add(msg);
        }
    }

    /// <summary>Sends the waiting output() text and sounds. DreamManager calls it at the end of each tick.</summary>
    public void FlushBatch() {
        FlushClientInfo();
        lock (_batch) {
            if (_batch.Count == 0)
                return;

            Session?.Channel.SendMessage(_batch.Count == 1 ? _batch[0] : new MsgBatch { Messages = _batch.ToArray() });
            _batch.Clear();
        }
    }

    public void HandleConnection(ICommonSession session) {
        lock (_batch) {
            _batch.Clear(); // For the old session
        }

        Session = session;

        Client = new DreamObjectClient(_objectTree.Client.ObjectDefinition, this, _screenOverlaySystem, _clientImagesSystem);
        Client.InitSpawn(new());

        _verbSystem?.UpdateClientVerbs(Client);
        Client.UpdatePvsView();
        SendClientInfoUpdate();
    }

    public void HandleDisconnection() {
        if (Session == null || Client == null) // Already disconnected?
            return;

        _verbSystem?.RemoveConnectionFromRepeatingVerbs(this);
        Session = null;
        EndUpload(null);

        // The client still has a reference to the mob when deleted, so we do this first
        Client.HardDelete();
        Client = null;

        // Start the next join with the mob as the eye
        Eye = null;
        EyeEntity(null);

        if(Mob is not null) {
            var oldMob = Mob;
            SetClientMob(null, true);
            oldMob.SpawnProc("Logout").Dispose();
        }
    }

    /// <summary>
    /// Sets the <see cref="Mob">connection's mob</see> without any side effects.
    /// </summary>
    private void SetClientMob(DreamObjectMob? newMob, bool preserveKey = false) {
        if(newMob == _mob)
            return;

        var oldMob = _mob;
        _mob = newMob;
        newMob?.IncRef();
        oldMob?.DecRef();

        if (oldMob is not null) {
            if(!preserveKey)
                oldMob.Key = null;
            oldMob.Connection = null;
        }

        StatObj = new(newMob);
        // The eye follows the mob (BYOND: client.eye is the mob by default). Also when it is null: a client that
        // joins again finds its old mob by key (client/New) and set only mob; the eye stayed null, and the client
        // was in no entity and drew nothing (MISC-24)
        if (Eye == oldMob) {
            Eye = newMob;
        }

        if (newMob is not null) {
            // If the mob is already owned by another player, kick them out
            newMob.Connection?.SetClientMob(null);

            newMob.Connection = this;
            if(!preserveKey)
                newMob.Key = Key;
        }

        SendMob(oldMob);
    }

    /// <summary>
    /// The client must know its mob also when client.eye is another atom (a pod that holds the mob, a camera): the
    /// mob's verbs and see_invisible apply. The mob is always sent to this client, as BYOND always knows it.
    /// </summary>
    private void SendMob(DreamObjectMob? oldMob) {
        if (Session == null || Client == null)
            return;

        var pvs = _entityManager.System<PvsOverrideSystem>();
        if (oldMob != null && _entityManager.EntityExists(oldMob.Entity))
            pvs.RemoveSessionOverride(oldMob.Entity, Session);
        if (_mob != null && _entityManager.EntityExists(_mob.Entity))
            pvs.AddSessionOverride(_mob.Entity, Session);
        QueueClientInfoUpdate();
    }

    public void UpdateStat() {
        if (Session == null || Client == null || _currentlyUpdatingStat)
            return;

        _currentlyUpdatingStat = true;
        _statPanels.Clear();

        DreamThread.Run("Stat", async state => {
            try {
                var statProc = Client.GetProc("Stat");

                (await state.Call(statProc, Client, Mob)).Dispose();
                if (Session.Status == SessionStatus.InGame) {
                    var msg = new MsgUpdateStatPanels(_statPanels);
                    Send(msg);
                }

                return DreamValue.Null;
            } finally {
                _currentlyUpdatingStat = false;
            }
        }).Dispose();
    }

    /// <summary>
    /// The server sends the atoms in client.view, moved by client.pixel_x/y (TGMC binoculars: view 31x27 moved 11
    /// tiles). The engine's fixed PVS square was too small: far objects were missing.
    /// </summary>
    public void UpdatePvsView(Vector2 pixelOffset) {
        _pixelOffset = pixelOffset;
        if (Session == null || Client == null)
            return;

        var cfg = IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>();
        var pvsSize = cfg.GetCVar(Robust.Shared.CVars.NetMaxUpdateRange);
        var iconSize = Math.Max(_dreamManager.WorldInstance.IconSize, 1);
        var viewSize = (Math.Max(Client.View.Width, Client.View.Height) + 2) * _groundScale + _groundReach;
        var scale = pvsSize > 0 ? Math.Max(1f, viewSize / pvsSize) : 1f;
        if (_entitySystemManager.TryGetEntitySystem<PvsOverrideSystem>(out var pvs))
            pvs.SetSessionView(Session, pixelOffset / iconSize, scale);
    }

    private Vector2 _pixelOffset;
    private float _groundScale = 1, _groundReach;

    /// <summary>On board of a ship in the air: how much more of the ground is on the screen, and tiles on top of that</summary>
    public void SetGroundView(float scale, float reach) {
        if (scale == _groundScale && reach == _groundReach)
            return;

        _groundScale = scale;
        _groundReach = reach;
        UpdatePvsView(_pixelOffset);
    }

    // MISC-43: client var sets only mark the client info. It goes before this connection's next message or when
    // the tick ends, once, and only when a value is not the same as in the last one sent.
    private bool _clientInfoQueued;
    private MsgUpdateClientInfo? _lastClientInfo;

    /// <summary>Count of client info messages sent to this connection (for tests)</summary>
    public int ClientInfoSent { get; private set; }

    public void QueueClientInfoUpdate() {
        _clientInfoQueued = true;
    }

    private void FlushClientInfo() {
        if (!_clientInfoQueued)
            return;

        _clientInfoQueued = false;
        if (Client == null)
            return;

        var msg = MakeClientInfo();
        if (_lastClientInfo != null && SameClientInfo(_lastClientInfo, msg))
            return;

        _lastClientInfo = msg;
        ClientInfoSent++;
        Session?.Channel.SendMessage(msg);
    }

    private static bool SameClientInfo(MsgUpdateClientInfo a, MsgUpdateClientInfo b) =>
        a.IconSize == b.IconSize && a.View.Width == b.View.Width && a.View.Height == b.View.Height &&
        a.MapFormat == b.MapFormat && a.ShowPopupMenus == b.ShowPopupMenus && a.CursorResource == b.CursorResource &&
        a.Fps == b.Fps && a.ClientColor.Equals(b.ClientColor) && a.Mob == b.Mob && a.PixelEntity == b.PixelEntity &&
        a.MobType == b.MobType && a.WorldName == b.WorldName && a.ServerCommit == b.ServerCommit &&
        a.ServerVersion == b.ServerVersion;

    /// <summary>Sends the client info now, also when it did not change (a new session)</summary>
    public void SendClientInfoUpdate() {
        _clientInfoQueued = false;
        var msg = MakeClientInfo();
        _lastClientInfo = msg;
        ClientInfoSent++;
        Send(msg);
    }

    private MsgUpdateClientInfo MakeClientInfo() {
        return new MsgUpdateClientInfo {
            IconSize = _dreamManager.WorldInstance.IconSize,
            View = Client!.View,
            MapFormat = _dreamManager.WorldInstance.MapFormat,
            ShowPopupMenus = Client!.ShowPopupMenus,
            CursorResource = Client!.CursorIcon?.Id ?? 0,
            Fps = Client!.Fps,
            ClientColor = Client!.Color,
            Mob = _mob != null && _entityManager.EntityExists(_mob.Entity) ? _entityManager.GetNetEntity(_mob.Entity) : NetEntity.Invalid,
            PixelEntity = Client!.PixelEntity != EntityUid.Invalid ? _entityManager.GetNetEntity(Client.PixelEntity) : NetEntity.Invalid,
            // For the client's bug reports
            MobType = _mob?.ObjectDefinition.Type ?? string.Empty,
            WorldName = _dreamManager.WorldInstance.GetVariable("name").TryGetValueAsString(out var worldName) ? worldName : string.Empty,
            ServerCommit = OpenDreamShared.BuildInfo.Commit,
            ServerVersion = OpenDreamShared.BuildInfo.Version
        };
    }

    public void SetOutputStatPanel(string name) {
        if (!_statPanels.ContainsKey(name))
            _statPanels.Add(name, new());

        _outputStatPanel = name;
    }

    public void AddStatPanelLine(string name, string value, string? atomRef) {
        if (_outputStatPanel == null || !_statPanels.ContainsKey(_outputStatPanel))
            SetOutputStatPanel("Stats");

        _statPanels[_outputStatPanel!].Add((name, value, atomRef));
    }

    public void HandleMsgSelectStatPanel(MsgSelectStatPanel message) {
        _selectedStatPanel = message.StatPanel;
    }

    public void HandleMsgPromptResponse(MsgPromptResponse message) {
        if (!_promptEvents.TryGetValue(message.PromptId, out var promptEvent)) {
            _sawmill.Warning($"{message.MsgChannel}: Received MsgPromptResponse for prompt {message.PromptId} which does not exist.");
            return;
        }

        if (message.Value is ClientFile file) {
            if (!_filePrompts.Remove(message.PromptId, out var types)) {
                _sawmill.Warning($"{message.MsgChannel}: Got a file for prompt {message.PromptId}, which doesn't take one");
                return;
            }

            _promptEvents.Remove(message.PromptId);
            FinishFilePrompt(promptEvent, file, types);
            return;
        }

        _filePrompts.Remove(message.PromptId);
        if (!TryConvertPromptResponse(message.Type, message.Value, out var value))
            throw new Exception($"Invalid prompt response '{value}'");

        promptEvent.Invoke(value);
        _promptEvents.Remove(message.PromptId);
    }

    public void HandleMsgSoundQueryResponse(MsgSoundQueryResponse message) {
        // PARITY NOTE: BYOND excludes certain sound datum vars like "volume" for no better reason than "it isn't tracked"
        // Well we track it so we send those vars too under the assumption that more info won't break anything

        if (!_promptEvents.TryGetValue(message.PromptId, out var promptEvent)) {
            _sawmill.Warning($"{message.MsgChannel}: Received MsgSoundQueryResponse for prompt {message.PromptId} which does not exist.");
            return;
        }

        DreamList allSounds = _objectTree.CreateList(message.Sounds.Count);
        foreach (var soundData in message.Sounds) {
            var sound = _objectTree.CreateObject(_objectTree.Sound);
            sound.SetVariableValue("channel", new DreamValue(soundData.Channel));
            sound.SetVariableValue("offset", new DreamValue(soundData.Offset));
            sound.SetVariableValue("volume", new DreamValue(soundData.Volume));
            sound.SetVariableValue("len", new DreamValue(soundData.Length));
            sound.SetVariableValue("repeat", new DreamValue(soundData.Repeat));
            sound.SetVariableValue("file", string.IsNullOrEmpty(soundData.File) ? DreamValue.Null : new DreamValue(soundData.File));

            allSounds.AddValue(new DreamValue(sound));
            sound.DecRef();
        }

        promptEvent.Invoke(new DreamValue(allSounds));
        _promptEvents.Remove(message.PromptId);
    }

    public void HandleMsgTopic(MsgTopic pTopic) {
        // href is the query without its "?", and params2list() decodes it once
        var href = pTopic.Query.StartsWith('?') ? pTopic.Query[1..] : pTopic.Query;
        var hrefList = DreamProcNativeRoot.Params2List(_objectTree, href);
        using var srcRefValue = hrefList.GetValue(new DreamValue("src"));
        var src = DreamValue.Null;

        if (srcRefValue.TryGetValueAsString(out var srcRef)) {
            src = _refManager.LocateRef(srcRef);
        }

        Client?.SpawnProc("Topic", usr: Mob, new(href), new(hrefList), src).Dispose();
        src.Dispose();
        hrefList.DecRef();
    }

    public void OutputDreamValue(DreamValue value) {
        // A sound file plays as sound(file) does, as in BYOND (TGMC's fake bwoink: SEND_SOUND(target, 'x.ogg'))
        if (value.TryGetValueAsDreamResource(out var outputResource) &&
            outputResource.ResourcePath is { } outputPath &&
            (outputPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) || outputPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))) {
            var fileSound = _objectTree.CreateObject(_objectTree.Sound);
            fileSound.SetVariableValue("file", value);
            OutputDreamValue(new DreamValue(fileSound));
            fileSound.DecRef();
            return;
        }

        if (value.TryGetValueAsDreamObject<DreamObjectSound>(out var sound)) {
            var msg = new MsgSound {
                SoundData = new SoundData {
                    Channel = sound.Channel,
                    Volume = sound.Volume,
                    Offset = sound.Offset,
                    Repeat = sound.Repeat,
                    Atom = GetSoundAtom(sound),
                    OffsetPosition = GetSoundOffset(sound),
                    Falloff = GetSoundFloatVar(sound, "falloff"),
                    Frequency = GetSoundFloatVar(sound, "frequency"),
                    Environment = GetSoundEnvironment(sound),
                    EnvironmentList = GetSoundFloatList(sound, "environment"),
                    Echo = GetSoundFloatList(sound, "echo"),
                    Status = (byte)Math.Clamp(GetSoundFloatVar(sound, "status"), 0f, 255f),
                    Wait = GetSoundFloatVar(sound, "wait") != 0
                }
            };

            using var file = sound.GetVariable("file");
            if (!file.TryGetValueAsDreamResource(out var soundResource)) {
                if (file.TryGetValueAsString(out var soundPath)) {
                    soundResource = _resourceManager.LoadResource(soundPath);
                } else if (!file.IsNull) {
                    throw new ArgumentException($"Cannot output {value}", nameof(value));
                }
            }

            msg.ResourceId = soundResource?.Id;
            var resourcePath = soundResource?.ResourcePath;
            if (resourcePath != null) {
                if (resourcePath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                    msg.Format = MsgSound.FormatType.Ogg;
                else if (resourcePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                    msg.Format = MsgSound.FormatType.Wav;
                else
                    throw new Exception($"Sound {resourcePath} is not a supported file type");
            }

            msg.SoundData.File = resourcePath ?? string.Empty;

            SendBatched(msg);
            return;
        }

        // BYOND: "usr << image" lets this player see the image (client.images), it prints nothing
        if (value.TryGetValueAsDreamObject<DreamObjectImage>(out _)) {
            Client?.Images.AddValue(value);
            return;
        }

        // Prune any remaining formatting
        var message = value.Stringify();
        message = StringFormatDecoder.RemoveFormatting(message);

        OutputControl(message, null);
    }

    private NetEntity GetSoundAtom(DreamObjectSound sound) {
        using DreamValue atomValue = sound.GetVariable("atom");

        return atomValue.TryGetValueAsDreamObject<DreamObjectMovable>(out var movable)
            ? _entityManager.GetNetEntity(movable.Entity)
            : NetEntity.Invalid;
    }

    private static Vector3 GetSoundOffset(DreamObjectSound sound) {
        float x = GetSoundFloatVar(sound, "x");
        float y = GetSoundFloatVar(sound, "y");
        float z = GetSoundFloatVar(sound, "z");

        using DreamValue transformValue = sound.GetVariable("transform");
        if (transformValue.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrix)) {
            x += matrix.C;
            y += matrix.F;
        }

        return new Vector3(x, y, z);
    }

    private static int GetSoundEnvironment(DreamObjectSound sound) {
        using DreamValue value = sound.GetVariable("environment");
        return value.TryGetValueAsInteger(out var preset) ? preset : -1;
    }

    /// <summary>A /sound list var as numbers (NaN for a value that is not a number), or null if not a list</summary>
    private static float[]? GetSoundFloatList(DreamObjectSound sound, string varName) {
        using DreamValue value = sound.GetVariable(varName);
        if (!value.TryGetValueAsDreamList(out var list))
            return null;

        var values = list.CopyToArray();
        var result = new float[values.Length];
        for (var i = 0; i < values.Length; i++)
            result[i] = values[i].TryGetValueAsFloat(out var f) ? f : float.NaN;
        return result;
    }

    private static float GetSoundFloatVar(DreamObjectSound sound, string varName) {
        using DreamValue value = sound.GetVariable(varName);
        return value.TryGetValueAsFloat(out var result) ? result : 0f;
    }

    public void OutputControl(string message, string? control) {
        var msg = new MsgOutput() {
            Value = message,
            Control = control
        };

        SendBatched(msg);
    }

    public Task<DreamValue> Prompt(DreamValueType types, string title, string message, string defaultValue) {
        var task = MakePromptTask(out var promptId);
        var msg = new MsgPrompt {
            PromptId = promptId,
            Title = title,
            Message = message,
            Types = types,
            DefaultValue = defaultValue
        };

        if (TakesFile(types))
            _filePrompts.Add(promptId, types);
        Send(msg);
        return task;
    }

    public Task<DreamValue> SoundQuery() {
        var task = MakePromptTask(out var promptId);
        var msg = new MsgSoundQuery {
            PromptId = promptId,
        };

        Send(msg);
        return task;
    }

    public async Task<DreamValue> PromptList(DreamValueType types, IDreamList list, string title, string message, DreamValue defaultValue) {
        DreamValue[] listValues = list.CopyToArray();
        foreach (var value in listValues)
            value.IncRef();

        List<string> promptValues = new(listValues.Length);
        foreach (var value in listValues) {
            if (types.HasFlag(DreamValueType.Obj) && !value.TryGetValueAsDreamObject<DreamObjectMovable>(out _))
                continue;
            if (types.HasFlag(DreamValueType.Mob) && !value.TryGetValueAsDreamObject<DreamObjectMob>(out _))
                continue;
            if (types.HasFlag(DreamValueType.Turf) && !value.TryGetValueAsDreamObject<DreamObjectTurf>(out _))
                continue;
            if (types.HasFlag(DreamValueType.Area) && !value.TryGetValueAsDreamObject<DreamObjectArea>(out _))
                continue;

            promptValues.Add(value.Stringify());
        }

        if (promptValues.Count == 0)
            return DreamValue.Null;

        var task = MakePromptTask(out var promptId);
        var msg = new MsgPromptList {
            PromptId = promptId,
            Title = title,
            Message = message,
            CanCancel = (types & DreamValueType.Null) == DreamValueType.Null,
            DefaultValue = defaultValue.Stringify(),
            Values = promptValues.ToArray()
        };

        Send(msg);

        // The client returns the index of the selected item, this needs turned back into the DreamValue.
        var selectedIndex = await task;
        if (selectedIndex.TryGetValueAsInteger(out int index) && index < listValues.Length) {
            var selected = listValues[index];

            selected.IncRef();
            foreach (var value in listValues)
                value.DecRef();

            return selected;
        }

        // Client returned an invalid value.
        // Return the first value in the list, or null if cancellable
        if (msg.CanCancel) {
            return DreamValue.Null;
        } else {
            listValues[0].IncRef();
            foreach (var value in listValues)
                value.DecRef();

            return listValues[0];
        }
    }

    public Task<DreamValue> WinExists(string controlId) {
        var task = MakePromptTask(out var promptId);
        var msg = new MsgWinExists() {
            PromptId = promptId,
            ControlId = controlId
        };

        Send(msg);

        return task;
    }

    public Task<DreamValue> WinGet(string controlId, string queryValue) {
        var task = MakePromptTask(out var promptId);
        var msg = new MsgWinGet() {
            PromptId = promptId,
            ControlId = controlId,
            QueryValue = queryValue
        };

        Send(msg);

        return task;
    }

    /// <summary>
    /// Asks the client to measure maptext. The server has neither the fonts nor the skin
    /// stylesheet, so it cannot answer this itself.
    /// </summary>
    public Task<DreamValue> MeasureText(string text, string? style, int width) {
        var task = MakePromptTask(out var promptId);
        var msg = new MsgMeasureText {
            PromptId = promptId,
            Text = text,
            Style = style ?? string.Empty,
            Width = width
        };

        Send(msg);

        return task;
    }

    public Task<DreamValue> Alert(string title, string message, string button1, string button2, string button3) {
        var task = MakePromptTask(out var promptId);
        var msg = new MsgAlert() {
            PromptId = promptId,
            Title = title,
            Message = message,
            Button1 = button1,
            Button2 = button2,
            Button3 = button3
        };

        Send(msg);
        return task;
    }

    private Task<DreamValue> MakePromptTask(out int promptId) {
        TaskCompletionSource<DreamValue> tcs = new();
        promptId = _nextPromptEvent++;

        _promptEvents.Add(promptId, response => {
            tcs.TrySetResult(response);
        });

        return tcs.Task;
    }

    public void BrowseResource(DreamResource resource, string filename) {
        if (resource.ResourceData == null)
            return;

        filename = NormalizeBrowseRscFilename(filename);
        var msg = new MsgBrowseResource() {
            Filename = filename,
            DataHash = CryptoGenericHashBlake2B.Hash(32, resource.ResourceData!, ReadOnlySpan<byte>.Empty)
        };
        _permittedBrowseRscFiles[filename] = resource;

        if (!string.IsNullOrEmpty(resource.ResourcePath)) {
            var resourceFilename = NormalizeBrowseRscFilename(Path.GetFileName(resource.ResourcePath));
            _permittedBrowseRscFiles.TryAdd(resourceFilename, resource);
        }

        if (_pendingBrowseRscRequests.Remove(filename)) {
            SendBrowseResourceResponse(filename, resource);
        }

        Send(msg);
    }

    /// <summary>In parts on the resource channels in turn (see <see cref="MsgBrowseResourceResponse"/>)</summary>
    private void SendBrowseResourceResponse(string filename, DreamResource resource) {
        var data = resource.ResourceData!;
        var cfg = IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>();
        var channels = Math.Clamp(cfg.GetCVar(OpenDreamShared.OpenDreamCVars.ResourceChannels), 0, MsgResource.MaxChannels);
        var offset = 0;
        do {
            var length = Math.Min(MsgBrowseResourceResponse.PartSize, data.Length - offset);
            var msg = new MsgBrowseResourceResponse {
                Filename = filename,
                Offset = offset,
                Total = data.Length,
                Data = offset == 0 && length == data.Length ? data : data.AsSpan(offset, length).ToArray(),
                Channel = channels > 0 ? 1 + (int)(_nextBrowseChannel++ % (uint)channels) : 0
            };

            Send(msg);
            offset += length;
        } while (offset < data.Length);
    }

    private uint _nextBrowseChannel;

    public void HandleBrowseResourceRequest(string filename) {
        filename = NormalizeBrowseRscFilename(filename);

        if(_permittedBrowseRscFiles.TryGetValue(filename, out var dreamResource)) {
            SendBrowseResourceResponse(filename, dreamResource);
        } else if (_resourceManager.TryLoadResource(filename, out dreamResource) && dreamResource.ResourceData != null) {
            // BYOND clients can use resource refs such as [0xc000001] directly
            // in browser HTML. Treat them as an implicit browse_rsc permission.
            _permittedBrowseRscFiles[filename] = dreamResource;
            SendBrowseResourceResponse(filename, dreamResource);
        } else {
            _pendingBrowseRscRequests.Add(filename);
            _sawmill.Debug($"Client({Session}) requested a browse_rsc file before it was permitted ({filename}).");
        }
    }

    public void Browse(string? body, string? options) {
        Browse(body, null, options);
    }

    public void Browse(DreamResource body, string? options) {
        Browse(null, body.ResourceData, options);
    }

    private void Browse(string? body, byte[]? bodyData, string? options) {
        var msg = ParseBrowseOptions(options);
        msg.HtmlSource = body;
        msg.BodyData = bodyData;
        Send(msg);
    }

    /// <summary>The browse() options text as a message, with no body</summary>
    public static MsgBrowse ParseBrowseOptions(string? options) {
        string? window = null;
        string? file = null;
        bool display = true;
        bool? titlebar = null, canClose = null, canResize = null, canMinimize = null;
        Vector2i size = (400, 400); // BYOND's popup size when browse() gives none

        if (options != null) {
            foreach (string option in options.Split(',', ';', '&')) {
                string optionTrimmed = option.Trim();

                if (optionTrimmed != string.Empty) {
                    string[] optionSeparated = optionTrimmed.Split("=", 2);
                    string key = optionSeparated[0];
                    string value = optionSeparated.Length > 1 ? optionSeparated[1] : string.Empty;

                    if (key == "window") {
                        window = value;
                    } else if (key == "file") {
                        file = value;
                    } else if (key == "display") {
                        display = value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    } else if (key == "titlebar") {
                        titlebar = value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    } else if (key is "can_close" or "can-close") {
                        canClose = value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    } else if (key is "can_resize" or "can-resize") {
                        canResize = value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    } else if (key is "can_minimize" or "can-minimize") {
                        canMinimize = value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    } else if (key == "size") {
                        // Games scale sizes by the client's window_scaling: take fractions, cut them as winset does
                        string[] sizeSeparated = value.Split("x", 2);
                        if (sizeSeparated.Length == 2 &&
                            float.TryParse(sizeSeparated[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var width) &&
                            float.TryParse(sizeSeparated[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var height))
                            size = ((int)width, (int)height);
                    }
                }
            }
        }

        return new MsgBrowse() {
            Size = size,
            Window = window,
            File = file,
            Display = display,
            Titlebar = titlebar,
            CanClose = canClose,
            CanResize = canResize,
            CanMinimize = canMinimize
        };
    }

    public void WinSet(string? controlId, string @params) {
        var msg = new MsgWinSet() {
            ControlId = controlId ?? string.Empty,
            Params = @params
        };

        Send(msg);
    }

    public void WinClone(string controlId, string cloneId) {
        var msg = new MsgWinClone() { ControlId = controlId, CloneId = cloneId };

        Send(msg);
    }

    /// <summary>
    /// Sends a URL to the client to open.
    /// Can be a website, a topic call, or another server to connect to.
    /// </summary>
    /// <param name="url">URL to open on the client's side</param>
    public void SendLink(string url) {
        var msg = new MsgLink {
            Url = url
        };

        Send(msg);
    }

    /// <summary>
    /// Prompts the user to save a file to disk
    /// </summary>
    /// <param name="file">File to save</param>
    /// <param name="suggestedName">Suggested name to save the file as</param>
    public void SendFile(DreamResource file, string suggestedName) {
        var msg = new MsgFtp {
            ResourceId = file.Id,
            SuggestedName = suggestedName
        };

        Send(msg);
    }

    /// <summary>Makes the client load sounds and icons ahead of time</summary>
    public void LoadResources(List<DreamResource> resources) {
        foreach (var resource in resources) {
            var extension = Path.GetExtension(resource.ResourcePath)?.ToLowerInvariant();
            var isSound = extension is ".ogg" or ".wav";
            if (!isSound && resource is not IconResource)
                continue;

            var kind = isSound ? MsgLoadResource.FileKind.Sound : MsgLoadResource.FileKind.Icon;
            SendBatched(new MsgLoadResource { ResourceId = resource.Id, Kind = kind });
        }
    }

    public bool TryConvertPromptResponse(DreamValueType type, object? value, out DreamValue converted) {
        bool CanBe(DreamValueType canBeType) => (type == DreamValueType.Anything) || ((type & canBeType) != 0x0);

        if (CanBe(DreamValueType.Null) && value == null) {
            converted = DreamValue.Null;
            return true;
        } else if (CanBe(DreamValueType.Text | DreamValueType.Message | DreamValueType.CommandText) && value is string strVal) {
            converted = new(strVal);
            return true;
        } else if (CanBe(DreamValueType.Num) && value is float numVal) {
            converted = new DreamValue(numVal);
            return true;
        } else if (CanBe(DreamValueType.Color) && value is Color colorVal) {
            converted = new DreamValue(colorVal.ToHexNoAlpha());
            return true;
        } else if (CanBe(type & DreamValueType.AllAtomTypes) && value is ClientObjectReference clientRef) {
            var atom = _dreamManager.GetFromClientReference(this, clientRef);

            if (atom != null) {
                if ((atom.IsSubtypeOf(_objectTree.Obj) && !CanBe(DreamValueType.Obj)) ||
                    (atom.IsSubtypeOf(_objectTree.Mob) && !CanBe(DreamValueType.Mob))) {
                    converted = default;
                    return false;
                }

                converted = new(atom);
                return true;
            }
        }

        converted = default;
        return false;
    }
}
